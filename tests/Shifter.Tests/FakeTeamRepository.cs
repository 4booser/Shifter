using Shifter.Domain.Entities;
using Shifter.Application.Common.Repositories;

namespace Shifter.Tests;

/// <summary>In-memory stand-in for the team repository, in the same spirit as the ones in Fakes.cs: the handlers only ask…</summary>
public sealed class FakeTeamRepository : ITeamRepository
{
    public List<Team> Teams { get; } = [];
    public List<CoverOffer> Offers { get; } = [];
    public List<CoverShift> Shifts { get; } = [];

    /// <summary>Placements the handler asked to delete on a handover.</summary>
    public List<int> DeletedShifts { get; } = [];

    private int _nextOfferId = 1;

    public Task<Team?> GetForMemberAsync(int teamId, int userId, CancellationToken ct)
        => Task.FromResult(Teams.FirstOrDefault(team =>
            team.Id == teamId && (team.Members ?? []).Any(m => m.UserId == userId)));

    public Task<CoverShift?> GetCoverShiftAsync(int dayShiftId, int[] userIds, CancellationToken ct)
        => Task.FromResult(Shifts.FirstOrDefault(shift =>
            shift.DayShiftId == dayShiftId && userIds.Contains(shift.OwnerUserId)));

    public Task<CoverOffer[]> GetOffersAsync(
        int teamId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
        => Task.FromResult(Offers
            .Where(offer => offer.TeamId == teamId && offer.Date >= from && offer.Date <= to)
            .ToArray());

    public Task<CoverOffer[]> GetOffersForShiftAsync(int dayShiftId, CancellationToken ct)
        => Task.FromResult(Offers.Where(offer => offer.DayShiftId == dayShiftId).ToArray());

    public Task<int> CountCoversTakenAsync(int userId, CancellationToken ct)
        => Task.FromResult(Offers.Count(offer => offer.ClaimantUserId == userId && offer.AcceptedAt != null));

    public Task<CoverOffer?> GetOfferAsync(int offerId, int teamId, CancellationToken ct)
        => Task.FromResult(Offers.FirstOrDefault(offer =>
            offer.Id == offerId && offer.TeamId == teamId));

    public Task AddOfferAsync(CoverOffer offer, CancellationToken ct)
    {
        offer.Id = _nextOfferId++;
        Offers.Add(offer);

        return Task.CompletedTask;
    }

    public Task RemoveOfferAsync(CoverOffer offer, CancellationToken ct)
    {
        Offers.Remove(offer);

        return Task.CompletedTask;
    }

    public Task<bool> AcceptOfferAsync(CoverOffer accepted, CancellationToken ct)
    {
        if (accepted.Accepted || accepted.DayShiftId is not int id) return Task.FromResult(false);

        // The repository's own rule: only a shift that is still on the
        // calendar and still unworked changes hands.
        bool standing = !DeletedShifts.Contains(id)
            && Shifts.Any(shift => shift.DayShiftId == id && !shift.Worked);

        if (!standing) return Task.FromResult(false);

        accepted.AcceptedAt = DateTime.UtcNow;
        accepted.DayShiftId = null;

        Offers.RemoveAll(offer => offer.DayShiftId == id && offer.Id != accepted.Id);
        DeletedShifts.Add(id);

        return Task.FromResult(true);
    }

    // ==== Not exercised by these tests ====

    public Task<Team[]> GetForUserAsync(int userId, CancellationToken ct)
        => Task.FromResult(Teams.Where(team =>
            (team.Members ?? []).Any(m => m.UserId == userId)).ToArray());

    public Task<Team?> GetByCodeAsync(string code, CancellationToken ct)
        => Task.FromResult(Teams.FirstOrDefault(team => team.InviteCode == code));

    public Task<bool> CodeExistsAsync(string code, CancellationToken ct)
        => Task.FromResult(Teams.Any(team => team.InviteCode == code));

    public Task AddAsync(Team team, CancellationToken ct)
    {
        Teams.Add(team);

        return Task.CompletedTask;
    }

    public Task AddMemberAsync(TeamMember member, CancellationToken ct) => Task.CompletedTask;

    public Task<ShiftSwap[]> RemoveMemberAsync(
        TeamMember member, DateTime now, DateOnly today, CancellationToken ct, int? heirUserId = null)
        => Task.FromResult(Array.Empty<ShiftSwap>());

    public Task HandOverAsync(int teamId, int fromUserId, int toUserId, CancellationToken ct)
    {
        Team team = Teams.Single(row => row.Id == teamId);

        team.OwnerUserId = toUserId;

        foreach (TeamMember member in team.Members ?? [])
        {
            if (member.UserId == toUserId) member.IsManager = true;
            if (member.UserId == fromUserId) member.IsManager = false;
        }

        return Task.CompletedTask;
    }

    public Task RemoveTeamAsync(Team team, CancellationToken ct)
    {
        Teams.Remove(team);

        return Task.CompletedTask;
    }

    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Placements the caller owns, for the visibility handler to edit.</summary>
    public List<DayShift> OwnedShifts { get; } = [];

    /// <summary>Who the last rota query was told shares their earnings.</summary>
    public int[] LastSharingUserIds { get; private set; } = [];

    /// <summary>Who the last rota query was told hides by default.</summary>
    public int[] LastPrivateUserIds { get; private set; } = [];

    /// <summary>What the rota query answers with, whoever asks.</summary>
    public List<RotaRow> RotaRows { get; } = [];

    public Task<RotaRow[]> GetRotaAsync(
        int[] userIds,
        int callerUserId,
        int[] sharingUserIds,
        int[] privateByDefaultUserIds,
        DateOnly from,
        DateOnly to,
        CancellationToken ct,
        TeamPlaces? places = null)
    {
        // Recorded rather than acted on: the filtering itself is SQL and is
        // verified against a real database, but which people the handler
        // classifies as sharing is a decision made in the handler, and that is
        // worth pinning here.
        LastSharingUserIds = sharingUserIds;
        LastPrivateUserIds = privateByDefaultUserIds;

        // Whatever a test put here comes back as it is, hidden rows and all:
        // this is the query that got the filter wrong, which is what the
        // handler's own look at each row is there for.
        return Task.FromResult(RotaRows.ToArray());
    }

    public Task<DayShift?> GetOwnShiftAsync(int dayShiftId, int userId, CancellationToken ct)
        => Task.FromResult(OwnedShifts.FirstOrDefault(shift =>
            shift.Id == dayShiftId && shift.Day?.UserId == userId));

    // ==== The door, and a member's place: not exercised by these tests ====

    public Task<Dictionary<int, int>> CountWaitingAsync(int[] teamIds, CancellationToken ct)
        => Task.FromResult(new Dictionary<int, int>());

    public Task<bool> IsWaitingAsync(int teamId, int userId, CancellationToken ct) => Task.FromResult(false);

    public Task AddJoinRequestAsync(TeamJoinRequest request, CancellationToken ct) => Task.CompletedTask;

    public Task<int> WithdrawJoinRequestAsync(int teamId, int userId, CancellationToken ct) => Task.FromResult(0);

    public Task<TeamJoinRequest[]> GetJoinRequestsAsync(int teamId, CancellationToken ct)
        => Task.FromResult(Array.Empty<TeamJoinRequest>());

    public Task<TeamJoinRequest?> GetJoinRequestAsync(int requestId, int teamId, CancellationToken ct)
        => Task.FromResult<TeamJoinRequest?>(null);

    public Task AnswerJoinRequestAsync(TeamJoinRequest request, TeamMember? admitted, CancellationToken ct)
        => Task.CompletedTask;

    public Task<JoinWait[]> GetWaitsAsync(int userId, CancellationToken ct) => Task.FromResult(Array.Empty<JoinWait>());

    public void Forget() { }

    public Task<bool> HasPlaceAsync(int userId, int locationId, CancellationToken ct) => Task.FromResult(false);

    public Task<ShiftSwap[]> BindToPlaceAsync(TeamMember member, int? locationId, DateTime now, CancellationToken ct)
        => Task.FromResult(Array.Empty<ShiftSwap>());
}
