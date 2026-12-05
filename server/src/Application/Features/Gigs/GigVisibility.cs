using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Gigs;

/// <summary>What the board shows whom: one rule, read by the board, by everything that acts on what the board showed, and by complaints and blocks.</summary>
public static class GigVisibility
{
    /// <summary>The listings the board shows this reader: not taken down, not posted by an account the board is closed to, not from somebody who blocked the reader, and not from somebody whose listings the reader hid.</summary>
    /// <remarks>Somebody who hid a person's card still sees that person's listings, and the other way round: if hiding a venue also took its owner's card away, the card vanishing would tell the reader whose venue it was.</remarks>
    public static IQueryable<GigListing> ShownTo(this IQueryable<GigListing> query, ShifterDbContext db, int userId)
        => query.Where(gig => gig.HiddenAt == null
            && gig.Owner!.GigBannedAt == null
            && !db.GigBlocks.Any(block =>
                (block.UserId == userId && block.BlockedUserId == gig.OwnerUserId && block.Kind != GigReportKind.Seeker)
                || (block.UserId == gig.OwnerUserId && block.BlockedUserId == userId)));

    /// <summary>The same rule for the cards of people looking for work.</summary>
    public static IQueryable<GigSeeker> ShownTo(this IQueryable<GigSeeker> query, ShifterDbContext db, int userId)
        => query.Where(seeker => seeker.HiddenAt == null
            && seeker.User!.GigBannedAt == null
            && !db.GigBlocks.Any(block =>
                (block.UserId == userId && block.BlockedUserId == seeker.UserId && block.Kind != GigReportKind.Listing)
                || (block.UserId == seeker.UserId && block.BlockedUserId == userId)));
}
