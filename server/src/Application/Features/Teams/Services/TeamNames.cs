using Microsoft.EntityFrameworkCore;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>What everybody who has been in a team is called there: the people in it now by their name now, and the people who have left by the name they had on the day they went.</summary>
public static class TeamNames
{
    public static async Task<Dictionary<int, string>> OfAsync(ShifterDbContext db, Team team, CancellationToken ct)
    {
        Dictionary<int, string> names = await db.TeamFormerMembers
            .AsNoTracking()
            .Where(former => former.TeamId == team.Id)
            .ToDictionaryAsync(former => former.UserId, former => former.DisplayName, ct);

        // Somebody who left and came back is who they are now.
        foreach (TeamMember member in team.Members ?? []) names[member.UserId] = member.DisplayName;

        return names;
    }
}
