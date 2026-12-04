namespace Shifter.Domain.Entities;

/// <summary>One Telegram chat bound to one account.</summary>
public sealed class TelegramLink
{
    /// <summary>The longest chat name kept: a Telegram username is at most 32 characters, a first and last name together up to 128.</summary>
    public const int ChatNameLength = 64;

    public int Id { get; set; }

    public int UserId { get; set; }

    public long ChatId { get; set; }

    /// <summary>The clock the chat speaks. Set when the chat is bound, from where the person last said they are; this default is only what a row written by hand starts with.</summary>
    public string TimeZone { get; set; } = "Europe/Kyiv";

    /// <summary>"ru", "uk" or "en".</summary>
    public string Language { get; set; } = "ru";

    /// <summary>Set by «начал»; consumed by «закончил».</summary>
    public DateTime? ClockInAtUtc { get; set; }

    /// <summary>The template «начал» was said for, so «закончил» files the shift under the same one. Null on a start from before the bot asked which shift it was.</summary>
    public int? ShiftId { get; set; }

    /// <summary>The @username or the name of the person in the chat, as Telegram gave it when the chat was bound: what the account page shows, so the owner can tell their own chat from somebody else's.</summary>
    public string? ChatName { get; set; }

    public DateTime LinkedAt { get; set; } = DateTime.UtcNow;
}
