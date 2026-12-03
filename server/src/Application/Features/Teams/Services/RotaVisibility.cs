namespace Shifter.Application.Features.Teams.Services;

/// <summary>What of one member's own calendar and outside work the rest of the crew may see. Every answer a team gets about somebody else's shifts is put to this rule before it goes out.</summary>
public static class RotaVisibility
{
    /// <summary>Whether the crew may see one placement.</summary>
    public static bool Allows(bool? teamVisible, bool ownerPrivateByDefault) => teamVisible switch
    {
        true => true,
        false => false,
        _ => !ownerPrivateByDefault,
    };

    /// <summary>
    /// Whether the crew may be told that somebody is out on a gig.
    ///
    /// Two things have to be true. The person has said yes themselves: a venue
    /// picking a reply that only asked about the place is the venue's wish,
    /// and the person has agreed to nothing yet. And they have not asked for
    /// their shifts to be kept from the crew — work taken somewhere else is
    /// the first thing that request is about, and an outing has no switch of
    /// its own to show it by.
    /// </summary>
    public static bool AllowsOuting(bool ownerPrivateByDefault, DateTime? acceptedAt, DateTime? openedAt)
        => !ownerPrivateByDefault && acceptedAt is not null && openedAt is not null;
}
