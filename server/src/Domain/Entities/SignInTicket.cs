namespace Shifter.Domain.Entities;

/// <summary>
/// The five minutes between a right password and the second factor. In the
/// database, so that a sign-in begun just before a restart, or on another
/// process, finishes on whichever one gets the code.
/// </summary>
public sealed class SignInTicket
{
    /// <summary>SHA-256 of the ticket handed to the client; the key.</summary>
    public required string TicketHash { get; set; }

    public int UserId { get; set; }

    public DateTime ExpiresAt { get; set; }
}
