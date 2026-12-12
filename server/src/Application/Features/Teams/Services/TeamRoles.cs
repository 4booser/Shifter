using Shifter.Application.Common.Exceptions;
using Shifter.Domain.Entities;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>
/// Who runs a team: its owner, and the members the owner made managers. Every route of a team asks here, so the
/// door, the board, the code and the crew list cannot come to disagree about who may touch them.
/// </summary>
public static class TeamRoles
{
    public static bool Owns(Team team, int userId) => team.OwnerUserId == userId;

    /// <summary>A manager the owner named. The owner is not one: owning already lets them do everything a manager does.</summary>
    public static bool Manages(Team team, int userId)
        => (team.Members ?? []).Any(member => member.UserId == userId && member.IsManager);

    /// <summary>The owner or a manager: whoever plans the rota and lets people in.</summary>
    public static bool Leads(Team team, int userId) => Owns(team, userId) || Manages(team, userId);

    /// <summary>Refuses anybody but the owner, with the reason the route gives.</summary>
    public static void RequireOwner(Team team, int userId, string refusal, string? code = null)
    {
        if (!Owns(team, userId)) throw new ForbiddenException(refusal, code);
    }

    /// <summary>Refuses anybody who neither owns nor manages the team, with the reason the route gives.</summary>
    public static void RequireLead(Team team, int userId, string refusal, string? code = null)
    {
        if (!Leads(team, userId)) throw new ForbiddenException(refusal, code);
    }
}
