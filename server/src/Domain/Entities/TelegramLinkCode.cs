namespace Shifter.Domain.Entities;

/// <summary>
/// An account's live pair of Telegram link secrets, five minutes to live: one
/// to type to the bot, one riding in the bot link. In the database rather than
/// in a process, so that whichever process reads the bot can take a pair any
/// process gave out, and a restart in between does not throw it away.
/// </summary>
public sealed class TelegramLinkCode
{
    /// <summary>The key: an account has one live pair at a time.</summary>
    public int UserId { get; set; }

    /// <summary>SHA-256 of the code to type, as it was issued.</summary>
    public required string CodeHash { get; set; }

    /// <summary>SHA-256 of the secret in the bot link.</summary>
    public required string StartHash { get; set; }

    public DateTime ExpiresAt { get; set; }

    /// <summary>The language the page that asked for the pair reads, for the bot to answer in once the chat is bound.</summary>
    public string? Language { get; set; }
}
