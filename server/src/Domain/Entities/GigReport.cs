namespace Shifter.Domain.Entities;

/// <summary>What on the board a complaint is about.</summary>
public enum GigReportKind
{
    Listing = 0,
    Seeker = 1,
    Review = 2,
}

/// <summary>Why somebody complained, from a short list a person can choose from in one tap.</summary>
public enum GigReportReason
{
    /// <summary>Money up front, a card number, a job that is not a job.</summary>
    Fraud = 0,
    Abuse = 1,
    /// <summary>Not hospitality work, or not work at all.</summary>
    NotAJob = 2,
    Other = 3,
}

/// <summary>One person's complaint about one thing on the board: a listing, a seeker's card or a review.</summary>
public sealed class GigReport
{
    public const int TextMax = 300;

    public int Id { get; set; }

    public int ReporterUserId { get; set; }
    public User? Reporter { get; set; }

    public GigReportKind Kind { get; set; }

    /// <summary>The listing, card or review id. Not a key: the thing may be gone by the time anybody reads this, and the complaint is still worth reading.</summary>
    public int TargetId { get; set; }

    /// <summary>Whose it is: the listing's owner, the card's person, the review's author.</summary>
    public int TargetUserId { get; set; }
    public User? TargetUser { get; set; }

    public GigReportReason Reason { get; set; }

    public string? Text { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>When somebody on the team dealt with it. Only unresolved complaints count towards hiding a thing on their own.</summary>
    public DateTime? ResolvedAt { get; set; }
}

/// <summary>One person choosing not to deal with another on the board: neither sees the other's listings or card, and neither can answer or call back the other.</summary>
public sealed class GigBlock
{
    public const int LabelMax = 80;

    public int Id { get; set; }

    /// <summary>Who chose it.</summary>
    public int UserId { get; set; }
    public User? User { get; set; }

    public int BlockedUserId { get; set; }
    public User? Blocked { get; set; }

    /// <summary>What the block was made from. The blocked person loses sight of everything of the blocker's; the blocker loses sight only of that kind of thing of theirs — a venue blocked from its listing still has its owner's card on the board, because a card vanishing at the same moment would tell the blocker whose venue it was.</summary>
    public GigReportKind Kind { get; set; }

    /// <summary>What the person saw them under when they chose this — a venue, or a name on a card — so the list of blocks can say who is on it without telling anybody who posted a listing.</summary>
    public string? Label { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
