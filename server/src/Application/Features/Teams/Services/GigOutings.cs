using Microsoft.EntityFrameworkCore;

using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>One member's hours away on a gig. The hours and nothing else: not the venue, not the money, not whether it is one night or a seat for good.</summary>
/// <param name="OnlyViewer">The reader's own outing, which the crew is not shown.</param>
public sealed record GigOuting(int UserId, DateOnly Date, TimeOnly Start, TimeOnly End, bool OnlyViewer = false);

/// <summary>The gig-board outings a crew is told about. The rota and the asking panel both read them here, so neither can show one the other would not.</summary>
public sealed class GigOutings
{
    private readonly ShifterDbContext _db;

    public GigOutings(ShifterDbContext db) => _db = db;

    /// <param name="viewerUserId">Whoever is reading, whose own outings are always included and marked where nobody else sees them. Null where the answer goes to the crew as a whole.</param>
    public async Task<GigOuting[]> ForCrewAsync(
        IEnumerable<TeamMember> members,
        DateOnly from,
        DateOnly to,
        CancellationToken ct,
        int? viewerUserId = null)
    {
        Dictionary<int, bool> shares = members.ToDictionary(
            member => member.UserId, member => member.ShareGigs);

        int[] userIds = [.. shares.Keys];

        var replies = await _db.GigResponses
            .AsNoTracking()
            .Where(reply => reply.AcceptedAt != null
                && userIds.Contains(reply.UserId)
                && reply.Listing!.Date >= from
                && reply.Listing.Date <= to
                && reply.Listing.Status != GigStatus.Closed)
            .Select(reply => new
            {
                reply.UserId,
                reply.AcceptedAt,
                reply.OpenedAt,
                reply.Listing!.Date,
                reply.Listing.StartTime,
                reply.Listing.EndTime,
            })
            .ToArrayAsync(ct);

        return [.. replies
            .Select(reply => new
            {
                Reply = reply,
                Shown = RotaVisibility.AllowsOuting(shares[reply.UserId], reply.AcceptedAt, reply.OpenedAt),
                Own = reply.UserId == viewerUserId && RotaVisibility.IsOuting(reply.AcceptedAt, reply.OpenedAt),
            })
            .Where(row => row.Shown || row.Own)
            .Select(row => new GigOuting(
                row.Reply.UserId, row.Reply.Date, row.Reply.StartTime, row.Reply.EndTime, OnlyViewer: !row.Shown))];
    }
}
