namespace Shifter.Domain.Entities;

/// <summary>A crew that shares a rota.</summary>
public sealed class Team
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Who may rename it, remove anybody from it, hand it on and delete it.</summary>
    public int OwnerUserId { get; set; }

    /// <summary>What someone types to join.</summary>
    public required string InviteCode { get; set; }

    /// <summary>When the code in force was issued. A code works for a week from then and is issued again by the owner.</summary>
    public DateTime InviteCodeIssuedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Whether somebody with the code waits for the owner or a manager to let them in, rather than joining at once.</summary>
    public bool JoinApproval { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<TeamMember>? Members { get; set; }
}

public sealed class TeamMember
{
    public int Id { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int UserId { get; set; }
    public User? User { get; set; }

    /// <summary>How this person appears to the others.</summary>
    public required string DisplayName { get; set; }

    /// <summary>The colour this person is drawn in on the shared calendar.</summary>
    public required string Colour { get; set; }

    /// <summary>Opt-in, and off for everyone who joined before it existed.</summary>
    public bool ShareEarnings { get; set; }

    /// <summary>May plan other people's time on the board.</summary>
    public bool IsManager { get; set; }

    /// <summary>What an unmarked shift does.</summary>
    public bool PrivateByDefault { get; set; }

    /// <summary>Whether the crew may see the hours of gigs this person has taken. Opt-in: work done somewhere else is nobody's business until its owner says so.</summary>
    public bool ShareGigs { get; set; }

    /// <summary>Still learning the room.</summary>
    public bool Trainee { get; set; }

    /// <summary>When the trial ends, where one was agreed.</summary>
    public DateOnly? TrialEndsOn { get; set; }

    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Which of this person's own places the team is, where they said so: then only shifts there reach its rota, its pool and its swaps. Unset, every shift of theirs does, as it always has.</summary>
    public int? LocationId { get; set; }
    public Location? Location { get; set; }
}

/// <summary>The name somebody went by in a team they are no longer in. What they did there stays as the team's history, and history reads better with a name on it than with a question mark.</summary>
public sealed class TeamFormerMember
{
    public int Id { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int UserId { get; set; }
    public User? User { get; set; }

    public required string DisplayName { get; set; }

    public DateTime LeftAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Somebody who has the code and is waiting to be let in. Not a member: nothing of the team is shown to them until the owner or a manager says yes.</summary>
public sealed class TeamJoinRequest
{
    public int Id { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    public int UserId { get; set; }
    public User? User { get; set; }

    /// <summary>The name they asked to be known by, which becomes their name on the rota once they are let in.</summary>
    public required string DisplayName { get; set; }

    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
}
