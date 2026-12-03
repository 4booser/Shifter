using Microsoft.EntityFrameworkCore;

using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>One member's hours away on a gig. The hours and nothing else: not the venue, not the money, not whether it is one night or a seat for good.</summary>
public sealed record GigOuting(int UserId, DateOnly Date, TimeOnly Start, TimeOnly End);

/// <summary>The gig-board outings a crew is told about. The rota and the asking panel both read them here, so neither can show one the other would not.</summary>
public static class GigOutings
{
    public static async Task<GigOuting[]> ForCrewAsync(
        ShifterDbContext db,
        IEnumerable<TeamMember> members,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        Dictionary<int, bool> keepsPrivate = members.ToDictionary(
            member => member.UserId, member => member.PrivateByDefault);

        int[] userIds = [.. keepsPrivate.Keys];

        var replies = await db.GigResponses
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
            .Where(reply => RotaVisibility.AllowsOuting(
                keepsPrivate[reply.UserId], reply.AcceptedAt, reply.OpenedAt))
            .Select(reply => new GigOuting(reply.UserId, reply.Date, reply.StartTime, reply.EndTime))];
    }
}
