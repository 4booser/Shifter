using Shifter.Domain.Entities;

namespace Shifter.Application.Common.Repositories;

public interface ITeamRepository
{
    Task<Team[]> GetForUserAsync(int userId, CancellationToken ct);

    /// <summary>Null when the team does not exist or the caller is not in it.</summary>
    Task<Team?> GetForMemberAsync(int teamId, int userId, CancellationToken ct);

    Task<Team?> GetByCodeAsync(string code, CancellationToken ct);

    Task<bool> CodeExistsAsync(string code, CancellationToken ct);

    Task AddAsync(Team team, CancellationToken ct);
    Task AddMemberAsync(TeamMember member, CancellationToken ct);

    /// <summary>
    /// Takes somebody out of a team as one write: their membership, what the
    /// board still holds for them from <paramref name="today"/> on, the days
    /// they blocked, the time off they had not yet taken, the offers to cover
    /// they made or were made, and every swap of theirs still waiting for an
    /// answer, which is called off. All of it lands or none of it does.
    /// Returns the swaps it called off, for whoever is on the other side.
    /// The name they went by is kept for the history they leave behind.
    /// Where the person is the owner, <paramref name="heirUserId"/> takes the
    /// team over in the same write.
    /// </summary>
    Task<ShiftSwap[]> RemoveMemberAsync(
        TeamMember member, DateTime now, DateOnly today, CancellationToken ct, int? heirUserId = null);

    /// <summary>
    /// Hands the team from <paramref name="fromUserId"/> to <paramref name="toUserId"/>
    /// as one write, and only while it is still the first one's and the second
    /// is still in it. Otherwise nothing is written and a
    /// <see cref="Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException"/> says the team changed.
    /// </summary>
    Task HandOverAsync(int teamId, int fromUserId, int toUserId, CancellationToken ct);

    Task RemoveTeamAsync(Team team, CancellationToken ct);
    Task SaveAsync(CancellationToken ct);

    /// <summary>The rota rows for a set of people over a range.</summary>
    Task<RotaRow[]> GetRotaAsync(
        int[] userIds,
        int callerUserId,
        int[] sharingUserIds,
        int[] privateByDefaultUserIds,
        DateOnly from,
        DateOnly to,
        CancellationToken ct,
        TeamPlaces? places = null);

    /// <summary>One of the caller's own placements, for setting whether the crew sees it.</summary>
    Task<DayShift?> GetOwnShiftAsync(int dayShiftId, int userId, CancellationToken ct);

    /// <summary>The placement someone is offering to take, with the facts an offer has to copy.</summary>
    Task<CoverShift?> GetCoverShiftAsync(int dayShiftId, int[] userIds, CancellationToken ct);

    Task<CoverOffer[]> GetOffersAsync(int teamId, DateOnly from, DateOnly to, CancellationToken ct);

    Task<CoverOffer[]> GetOffersForShiftAsync(int dayShiftId, CancellationToken ct);

    /// <summary>How many shifts somebody has taken over from a teammate: the accepted offers on which they were the one stepping in.</summary>
    Task<int> CountCoversTakenAsync(int userId, CancellationToken ct);

    Task<CoverOffer?> GetOfferAsync(int offerId, int teamId, CancellationToken ct);

    Task AddOfferAsync(CoverOffer offer, CancellationToken ct);
    Task RemoveOfferAsync(CoverOffer offer, CancellationToken ct);

    /// <summary>Hands the shift over as one write: the offer is accepted, the owner stops working the shift and every other offer on it is dropped, or nothing changes at all. False when there was nothing left to hand over — the offer was taken by another answer at the same moment, or the shift has been worked or removed since.</summary>
    Task<bool> AcceptOfferAsync(CoverOffer accepted, CancellationToken ct);
}

/// <summary>What accepting an offer is allowed to know about the placement.</summary>
public sealed record CoverShift(
    int DayShiftId,
    int OwnerUserId,
    DateOnly Date,
    string ShiftName,
    TimeOnly StartTime,
    TimeOnly EndTime,
    bool NeedsCover,
    bool Worked,
    /// <summary>Whether the owner has said anything about showing this one.</summary>
    bool? TeamVisible = null,
    /// <summary>The owner's place the shift is at, for a team bound to one of their places.</summary>
    int? LocationId = null);

/// <summary>What the rota query is allowed to know about someone's day.</summary>
public sealed record RotaRow(
    /// <summary>Identifies the placement, so an offer can name which one.</summary>
    int DayShiftId,
    int UserId,
    DateOnly Date,
    string ShiftName,
    string? Symbol,
    string? Colour,
    TimeOnly StartTime,
    TimeOnly EndTime,
    int BreakMinutes,
    bool Worked,
    bool NeedsCover,
    /// <summary>Null for "follow my default", which is most shifts.</summary>
    bool? TeamVisible,
    /// <summary>Null for everyone who has not opted in — not blanked afterwards, never selected in the first place.</summary>
    decimal? Pay,
    /// <summary>The owner's place the shift is at, for a team bound to one of their places. Never sent anywhere.</summary>
    int? LocationId = null);

/// <summary>
/// Which shifts reach a team from people who bound it to one of their own
/// places: only the ones at that place. Everybody else's reach it from
/// wherever they are, as before there was such a thing as binding.
/// </summary>
public sealed record TeamPlaces(int[] BoundUserIds, int[] LocationIds)
{
    public static readonly TeamPlaces None = new([], []);

    public static TeamPlaces Of(IEnumerable<TeamMember> members)
    {
        TeamMember[] bound = members.Where(member => member.LocationId is not null).ToArray();

        return new TeamPlaces(
            bound.Select(member => member.UserId).ToArray(),
            bound.Select(member => member.LocationId!.Value).ToArray());
    }

    /// <summary>The same rule, for one shift already read: a team bound to a place sees nothing of the owner's from anywhere else, a shift with no place among them.</summary>
    public static bool Allows(TeamMember? owner, int? locationId)
        => owner?.LocationId is not int bound || bound == locationId;
}
