namespace Shifter.Domain.Entities;

/// <summary>One time the contacts on a card were shown to somebody: whose card, who asked, and when. The board lists people without their phone numbers; a number is asked for one card at a time, and each asking leaves this behind.</summary>
public sealed class GigContactView
{
    public int Id { get; set; }

    /// <summary>The card whose contacts were shown.</summary>
    public int SeekerId { get; set; }
    public GigSeeker? Seeker { get; set; }

    /// <summary>The account they were shown to.</summary>
    public int ViewerUserId { get; set; }
    public User? Viewer { get; set; }

    public DateTime ViewedAt { get; set; } = DateTime.UtcNow;
}
