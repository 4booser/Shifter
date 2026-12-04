namespace Shifter.Domain.Entities;

/// <summary>Who runs a team once the person running it is gone, whether they left it or closed their account.</summary>
public static class TeamSuccession
{
    /// <summary>
    /// A manager first: they are already trusted with the rota. Then whoever
    /// has been there longest, because the crew knows them, and it is the one
    /// ordering nobody has to be told. Null when nobody else is left, and the
    /// team then goes.
    /// </summary>
    public static TeamMember? Heir(Team team, int leavingUserId)
        => (team.Members ?? [])
            .Where(member => member.UserId != leavingUserId)
            .OrderByDescending(member => member.IsManager)
            .ThenBy(member => member.Id)
            .FirstOrDefault();
}
