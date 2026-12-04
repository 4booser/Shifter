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
    /// Two things have to be true. The person has said yes to the gig
    /// themselves: a venue picking a reply that only asked about the place is
    /// the venue's wish, and the person has agreed to nothing yet. And they
    /// have said the crew may see their gigs, with a switch of its own: work
    /// taken somewhere else is shown to nobody until its owner says so,
    /// whatever they do with their shifts here.
    /// </summary>
    public static bool AllowsOuting(bool ownerSharesGigs, DateTime? acceptedAt, DateTime? openedAt)
        => ownerSharesGigs && IsOuting(acceptedAt, openedAt);

    /// <summary>Whether a reply is a gig its person is going out to at all: picked by the venue, and agreed to by the person.</summary>
    public static bool IsOuting(DateTime? acceptedAt, DateTime? openedAt)
        => acceptedAt is not null && openedAt is not null;
}
