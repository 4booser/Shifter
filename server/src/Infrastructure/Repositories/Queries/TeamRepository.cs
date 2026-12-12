using Microsoft.EntityFrameworkCore;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;

namespace Shifter.Infrastructure.Repositories.Queries;

public class TeamRepository : ITeamRepository
{
    private readonly ShifterDbContext _db;

    public TeamRepository(ShifterDbContext db)
        => _db = db;

    public async Task<Team[]> GetForUserAsync(int userId, CancellationToken ct)
    {
        return await _db.Teams
            .AsNoTracking()
            .Include(team => team.Members)
            .Where(team => team.Members!.Any(member => member.UserId == userId))
            .OrderBy(team => team.Name)
            .ToArrayAsync(ct);
    }

    public async Task<Team?> GetForMemberAsync(int teamId, int userId, CancellationToken ct)
    {
        // Membership is part of the lookup rather than a check afterwards, so
        // there is no path that returns a team to someone outside it.
        return await _db.Teams
            .Include(team => team.Members)
            .FirstOrDefaultAsync(
                team => team.Id == teamId && team.Members!.Any(m => m.UserId == userId),
                ct);
    }

    public async Task<Team?> GetByCodeAsync(string code, CancellationToken ct)
    {
        return await _db.Teams
            .Include(team => team.Members)
            .FirstOrDefaultAsync(team => team.InviteCode == code, ct);
    }

    public async Task<bool> CodeExistsAsync(string code, CancellationToken ct)
        => await _db.Teams.AnyAsync(team => team.InviteCode == code, ct);

    public async Task AddAsync(Team team, CancellationToken ct)
    {
        await _db.Teams.AddAsync(team, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task AddMemberAsync(TeamMember member, CancellationToken ct)
    {
        await _db.TeamMembers.AddAsync(member, ct);
        await _db.SaveChangesAsync(ct);
    }

    public Task<ShiftSwap[]> RemoveMemberAsync(
        TeamMember member, DateTime now, DateOnly today, CancellationToken ct, int? heirUserId = null)
        // Leaving is one write. Nothing below hangs off the member row, so
        // nothing went with it by itself: the board kept asking shifts of
        // somebody who could no longer answer, counted them as cover, showed
        // the crew why they could not work a day, and let a colleague agree to
        // a swap that took a shift off the calendar of a person no longer in
        // the team. And done as separate statements, a failure between two of
        // them would leave somebody half out.
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry starts over, and must not find the last attempt's rows waiting.
            _db.ChangeTracker.Clear();

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            int team = member.TeamId;
            int user = member.UserId;

            // An owner leaving a team that still has people in it hands it on
            // before going: claimed only while it is still theirs, so two
            // hand-overs at once cannot both land.
            if (heirUserId is int heir)
            {
                int handed = await _db.Teams
                    .Where(row => row.Id == team && row.OwnerUserId == user)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.OwnerUserId, heir), ct);

                if (handed == 0) throw new DbUpdateConcurrencyException("The team changed hands while it was being left.");

                // The heir has to be there still: one leaving at this moment
                // would leave a team owned by somebody not in it.
                int kept = await _db.TeamMembers
                    .Where(row => row.TeamId == team && row.UserId == heir)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.IsManager, true), ct);

                if (kept == 0) throw new DbUpdateConcurrencyException("The heir left while the team was being left.");
            }
            else
            {
                // Anybody else goes only while the team is not theirs. The
                // caller read the team before this, and an owner leaving in
                // between may have handed it to exactly this person: deleting
                // them then would leave a team owned by somebody not in it.
                // The team's row is claimed here, so an owner's hand-over that
                // has not landed yet waits for this write and then finds its
                // heir gone, and one that has landed is seen.
                int stays = await _db.Teams
                    .Where(row => row.Id == team && row.OwnerUserId != user)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.OwnerUserId, row => row.OwnerUserId), ct);

                if (stays == 0) throw new DbUpdateConcurrencyException("The team became theirs while they were leaving it.");
            }

            await _db.TeamMembers
                .Where(row => row.Id == member.Id)
                .ExecuteDeleteAsync(ct);

            // The name they went by stays with what they did here: last
            // month's board, the holiday that was approved, the swap they made.
            await _db.TeamFormerMembers
                .Where(row => row.TeamId == team && row.UserId == user)
                .ExecuteDeleteAsync(ct);

            _db.TeamFormerMembers.Add(new TeamFormerMember
            {
                TeamId = team,
                UserId = user,
                DisplayName = member.DisplayName,
                LeftAt = now,
            });

            await _db.SaveChangesAsync(ct);

            // From today on, whatever state it is in: a draft, a question
            // still open, a shift they took or one they turned down. What is
            // behind them is what happened, and stays.
            await _db.PlannedAssignments
                .Where(row => row.TeamId == team && row.UserId == user && row.Date >= today)
                .ExecuteDeleteAsync(ct);

            // All of them, the past ones too: a blocked day is the person's
            // own word with their own reason on it, and was only ever there
            // for the people planning around them.
            await _db.Availabilities
                .Where(row => row.TeamId == team && row.UserId == user)
                .ExecuteDeleteAsync(ct);

            // A request nobody answered, and time off that has not run out
            // yet. Leave that is over stays with the rest of the history.
            await _db.LeaveRequests
                .Where(row => row.TeamId == team
                    && row.UserId == user
                    && (row.Status == LeaveStatus.Pending || row.To >= today))
                .ExecuteDeleteAsync(ct);

            // Offers still open, made by them or made to them. One already
            // accepted is the record of a shift that changed hands.
            await _db.CoverOffers
                .Where(row => row.TeamId == team
                    && row.AcceptedAt == null
                    && (row.OwnerUserId == user || row.ClaimantUserId == user))
                .ExecuteDeleteAsync(ct);

            ShiftSwap[] waiting = await _db.ShiftSwaps
                .AsNoTracking()
                .Where(row => row.TeamId == team
                    && row.Status == SwapStatus.Pending
                    && (row.ProposerUserId == user || row.TargetUserId == user))
                .ToArrayAsync(ct);

            List<ShiftSwap> calledOff = [];

            // One at a time, and only while it is still waiting: an answer
            // given at this very moment stands, and nobody is then told that
            // a swap they have just agreed is off.
            foreach (ShiftSwap swap in waiting)
            {
                int cancelled = await _db.ShiftSwaps
                    .Where(row => row.Id == swap.Id && row.Status == SwapStatus.Pending)
                    .ExecuteUpdateAsync(
                        set => set
                            .SetProperty(row => row.Status, SwapStatus.Cancelled)
                            .SetProperty(row => row.RespondedAt, now),
                        ct);

                if (cancelled == 1) calledOff.Add(swap);
            }

            await transaction.CommitAsync(ct);

            return calledOff.ToArray();
        });

    public Task HandOverAsync(int teamId, int fromUserId, int toUserId, CancellationToken ct)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // The team the caller read is let go of: it says who owned it
            // then, and anything written later on this context, a push's
            // bookkeeping say, must not save that over what lands here.
            _db.ChangeTracker.Clear();

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            // Claimed only while it is still the caller's: two hand-overs
            // started together both read the caller as owner, and without
            // this the later one would quietly undo the first.
            int handed = await _db.Teams
                .Where(row => row.Id == teamId && row.OwnerUserId == fromUserId)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.OwnerUserId, toUserId), ct);

            if (handed == 0) throw new DbUpdateConcurrencyException("The team changed hands while it was being handed on.");

            // The new owner has to be in the team still. Marked a manager, the
            // way an heir is, so that should the team pass on again they are
            // first in line.
            int kept = await _db.TeamMembers
                .Where(row => row.TeamId == teamId && row.UserId == toUserId)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.IsManager, true), ct);

            if (kept == 0) throw new DbUpdateConcurrencyException("The new owner left while the team was being handed on.");

            // The person handing it on is one of the crew now, and the new
            // owner decides whether they plan.
            await _db.TeamMembers
                .Where(row => row.TeamId == teamId && row.UserId == fromUserId)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.IsManager, false), ct);

            await transaction.CommitAsync(ct);
        });

    public Task RemoveTeamAsync(Team team, CancellationToken ct)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            // The team's row before its people's, the order every write that
            // changes who is in a team takes them in. Removed by the tracker
            // the member rows go first, and somebody leaving at this moment,
            // who holds the team and is on their way to their own row, waited
            // for this while this waited for them, until the database gave up
            // on one of the two a second later.
            await LockTeamsAsync($"""SELECT 1 FROM "Teams" WHERE "Id" = {team.Id} FOR NO KEY UPDATE""", ct);

            _db.Teams.Remove(team);
            await _db.SaveChangesAsync(ct);

            await transaction.CommitAsync(ct);
        });

    /// <summary>Claims team rows, the way a no-op update of one does, with the rows named and ordered by the statement.</summary>
    private Task LockTeamsAsync(FormattableString claim, CancellationToken ct)
        => _db.Database.ExecuteSqlInterpolatedAsync(claim, ct);

    public async Task SaveAsync(CancellationToken ct)
        => await _db.SaveChangesAsync(ct);

    public async Task<RotaRow[]> GetRotaAsync(
        int[] userIds,
        int callerUserId,
        int[] sharingUserIds,
        int[] privateByDefaultUserIds,
        DateOnly from,
        DateOnly to,
        CancellationToken ct,
        TeamPlaces? places = null)
    {
        int[] boundUsers = (places ?? TeamPlaces.None).BoundUserIds;
        int[] boundPlaces = (places ?? TeamPlaces.None).LocationIds;

        // Projected in the database to exactly the columns a rota may show.
        // Tips, sales and rates are never read, so they cannot escape by
        // accident later on. The rate is the one exception and it does not
        // leave this method: it is read only for people who share earnings, is
        // turned into a total below, and RotaRow has nowhere to put it.
        var rows = await _db.DayShifts
            .AsNoTracking()
            .Where(entry =>
                entry.Day != null
                && userIds.Contains(entry.Day.UserId)
                && entry.Day.Date >= from
                && entry.Day.Date <= to
                // Your own shifts always come back, hidden ones included: the
                // point of hiding one is knowing you have. The rest is
                // RotaVisibility.Allows said in SQL, so that what the crew may
                // not see is never read; the handler asks the rule itself
                // about every row that comes back.
                && (entry.Day.UserId == callerUserId
                    || entry.TeamVisible == true
                    || (entry.TeamVisible == null
                        && !privateByDefaultUserIds.Contains(entry.Day.UserId)))
                // A team its person bound to one of their places sees only
                // the shifts there, theirs included: the rota of the bar is
                // not where the café's hours belong, nor its pay.
                && (!boundUsers.Contains(entry.Day.UserId)
                    || (entry.Shift!.LocationId != null && boundPlaces.Contains(entry.Shift.LocationId.Value))))
            .Select(entry => new
            {
                Row = new RotaRow(
                    entry.Id,
                    entry.Day!.UserId,
                    entry.Day.Date,
                    entry.Shift!.Name,
                    entry.Shift.Symbol,
                    // The template's own colour first, the place's as a
                    // fallback — the same order the calendar uses, so one shift
                    // is not two colours depending on which screen it is on.
                    entry.Shift.Colour ?? entry.Shift.Location!.Colour,
                    entry.StartTime,
                    entry.EndTime,
                    entry.BreakMinutes,
                    entry.Worked,
                    entry.NeedsCover,
                    entry.TeamVisible,
                    null,
                    entry.Shift.LocationId),
                Period = sharingUserIds.Contains(entry.Day.UserId)
                    ? (SalaryPeriod?)entry.SalaryPeriod
                    : null,
                Amount = sharingUserIds.Contains(entry.Day.UserId)
                    ? entry.SalaryAmount
                    : null,
            })
            .ToArrayAsync(ct);

        return [.. rows.Select(row => row.Row with { Pay = PayFor(row.Row, row.Period, row.Amount) })];
    }

    /// <summary>The same arithmetic <see cref="DayShift.Pay"/> does, on the projected row.</summary>
    private static decimal? PayFor(RotaRow row, SalaryPeriod? period, decimal? amount)
    {
        if (period is null) return null;

        TimeSpan span = row.EndTime - row.StartTime;

        if (span < TimeSpan.Zero) span += TimeSpan.FromDays(1);

        TimeSpan paid = span - TimeSpan.FromMinutes(row.BreakMinutes);

        if (paid < TimeSpan.Zero) paid = TimeSpan.Zero;

        return period switch
        {
            SalaryPeriod.Hour => (amount ?? 0m) * (decimal)paid.TotalHours,
            SalaryPeriod.Day => amount ?? 0m,
            // Null, not zero. A salaried day is not a free day, and a caller
            // adding these up got a rota that looked cheaper the more salaried
            // people were on it. Null already means "no figure here" for
            // everybody who has not shared, and this is the same answer for a
            // different reason.
            _ => null,
        };
    }

    public async Task<DayShift?> GetOwnShiftAsync(int dayShiftId, int userId, CancellationToken ct)
    {
        // Ownership is in the lookup, not a check after it, so there is no path
        // that hands back somebody else's placement to be edited.
        return await _db.DayShifts
            .Where(entry => entry.Id == dayShiftId && entry.Day!.UserId == userId)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<CoverShift?> GetCoverShiftAsync(
        int dayShiftId,
        int[] userIds,
        CancellationToken ct)
    {
        // The owner set is part of the query rather than a check afterwards:
        // a placement belonging to somebody outside the team is simply not
        // found, and nothing about it is read on the way to saying so.
        return await _db.DayShifts
            .AsNoTracking()
            .Where(entry =>
                entry.Id == dayShiftId
                && entry.Day != null
                && userIds.Contains(entry.Day.UserId))
            .Select(entry => new CoverShift(
                entry.Id,
                entry.Day!.UserId,
                entry.Day.Date,
                entry.Shift!.Name,
                entry.StartTime,
                entry.EndTime,
                entry.NeedsCover,
                entry.Worked,
                entry.TeamVisible,
                entry.Shift.LocationId))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<CoverOffer[]> GetOffersAsync(
        int teamId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        return await _db.CoverOffers
            .AsNoTracking()
            .Where(offer => offer.TeamId == teamId && offer.Date >= from && offer.Date <= to)
            .OrderBy(offer => offer.CreatedAt)
            .ToArrayAsync(ct);
    }

    public async Task<CoverOffer[]> GetOffersForShiftAsync(int dayShiftId, CancellationToken ct)
    {
        return await _db.CoverOffers
            .Where(offer => offer.DayShiftId == dayShiftId)
            .ToArrayAsync(ct);
    }

    public Task<int> CountCoversTakenAsync(int userId, CancellationToken ct)
        => _db.CoverOffers
            .AsNoTracking()
            .CountAsync(offer => offer.ClaimantUserId == userId && offer.AcceptedAt != null, ct);

    public async Task<CoverOffer?> GetOfferAsync(int offerId, int teamId, CancellationToken ct)
    {
        return await _db.CoverOffers
            .FirstOrDefaultAsync(offer => offer.Id == offerId && offer.TeamId == teamId, ct);
    }

    public async Task AddOfferAsync(CoverOffer offer, CancellationToken ct)
    {
        await _db.CoverOffers.AddAsync(offer, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task RemoveOfferAsync(CoverOffer offer, CancellationToken ct)
    {
        _db.CoverOffers.Remove(offer);
        await _db.SaveChangesAsync(ct);
    }

    public Task<bool> AcceptOfferAsync(CoverOffer accepted, CancellationToken ct)
        // The offer accepted, the day moved, the shift gone and the other
        // offers dropped are one write. As separate statements a failure at
        // the end left the shift deleted with nobody having been given it.
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry starts over, and must not find the last attempt's rows waiting.
            _db.ChangeTracker.Clear();

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            if (accepted.DayShiftId is not int id) return false;

            DateTime now = DateTime.UtcNow;

            // The day is moved by hand, for the delete below leaves no entity
            // to count: a screen holding the day would put the shift back with
            // its next save. And it is moved before anything else, because the
            // day is the one row every answer about this shift has in common.
            // Each used to claim its own offer first, and two different offers
            // on one shift answered together then held a row apiece and waited
            // for the other's, until the database gave up on one of them a
            // second later. Queued here, the second has taken nothing yet.
            await _db.Days
                .Where(day => _db.DayShifts.Any(entry => entry.DayId == day.Id && entry.Id == id))
                .ExecuteUpdateAsync(set => set.SetProperty(day => day.Version, day => day.Version + 1), ct);

            // Claimed by a write that only lands on an offer still open: the
            // answer that waited its turn finds the offer taken or dropped,
            // and leaves without a commit, which puts the day back as well.
            int claimed = await _db.CoverOffers
                .Where(offer => offer.Id == accepted.Id
                    && offer.AcceptedAt == null
                    && offer.DayShiftId == id)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(offer => offer.AcceptedAt, (DateTime?)now)
                        .SetProperty(offer => offer.DayShiftId, (int?)null),
                    ct);

            if (claimed == 0) return false;

            // A swap waiting on this shift is off: its owner has given it to
            // somebody, and the first yes is the one that stands. Called off
            // before the shift goes, while the swap still names it; should
            // the hand-over not go through, this goes back with it.
            await _db.ShiftSwaps
                .Where(swap => swap.Status == SwapStatus.Pending
                    && (swap.ProposerDayShiftId == id || swap.TargetDayShiftId == id))
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(swap => swap.Status, SwapStatus.Cancelled)
                        .SetProperty(swap => swap.RespondedAt, (DateTime?)now),
                    ct);

            // Only a shift nobody has worked. One that was worked since it was
            // offered around is hours and pay on its owner's calendar, and
            // handing it over would delete them; one already taken off the
            // calendar leaves nothing to hand over either.
            int removed = await _db.DayShifts
                .Where(entry => entry.Id == id && !entry.Worked)
                .ExecuteDeleteAsync(ct);

            if (removed == 0) return false;

            // The other offers on the same shift are dropped rather than left
            // pending: the shift is gone, and an offer to take something that
            // no longer exists is only confusing. The key from offer to shift
            // already does this; said here as well, because it is the point.
            await _db.CoverOffers
                .Where(offer => offer.DayShiftId == id && offer.Id != accepted.Id)
                .ExecuteDeleteAsync(ct);

            await transaction.CommitAsync(ct);

            accepted.AcceptedAt = now;
            accepted.DayShiftId = null;

            return true;
        });

    public Task<Dictionary<int, int>> CountWaitingAsync(int[] teamIds, CancellationToken ct)
        => _db.TeamJoinRequests
            .AsNoTracking()
            .Where(row => teamIds.Contains(row.TeamId))
            .GroupBy(row => row.TeamId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, ct);

    public Task<bool> IsWaitingAsync(int teamId, int userId, CancellationToken ct)
        => _db.TeamJoinRequests
            .AsNoTracking()
            .AnyAsync(row => row.TeamId == teamId && row.UserId == userId, ct);

    public async Task AddJoinRequestAsync(TeamJoinRequest request, CancellationToken ct)
    {
        _db.TeamJoinRequests.Add(request);

        await _db.SaveChangesAsync(ct);
    }

    public Task<int> WithdrawJoinRequestAsync(int teamId, int userId, CancellationToken ct)
        => _db.TeamJoinRequests
            .Where(row => row.TeamId == teamId && row.UserId == userId)
            .ExecuteDeleteAsync(ct);

    public Task<TeamJoinRequest[]> GetJoinRequestsAsync(int teamId, CancellationToken ct)
        => _db.TeamJoinRequests
            .AsNoTracking()
            .Where(row => row.TeamId == teamId)
            .OrderBy(row => row.RequestedAt)
            .ThenBy(row => row.Id)
            .ToArrayAsync(ct);

    public Task<TeamJoinRequest?> GetJoinRequestAsync(int requestId, int teamId, CancellationToken ct)
        => _db.TeamJoinRequests
            .FirstOrDefaultAsync(row => row.Id == requestId && row.TeamId == teamId, ct);

    public async Task AnswerJoinRequestAsync(TeamJoinRequest request, TeamMember? admitted, CancellationToken ct)
    {
        if (admitted is not null) _db.TeamMembers.Add(admitted);

        // The membership and the end of the wait land together, so nobody is
        // ever both a member and still at the door.
        _db.TeamJoinRequests.Remove(request);

        await _db.SaveChangesAsync(ct);
    }

    public Task<JoinWait[]> GetWaitsAsync(int userId, CancellationToken ct)
        => _db.TeamJoinRequests
            .AsNoTracking()
            .Where(row => row.UserId == userId)
            // A request left from before they got in is not a wait.
            .Where(row => !row.Team!.Members!.Any(member => member.UserId == userId))
            .OrderBy(row => row.RequestedAt)
            .Select(row => new JoinWait(row.TeamId, row.Team!.Name, row.RequestedAt))
            .ToArrayAsync(ct);

    public void Forget() => _db.ChangeTracker.Clear();

    public Task<bool> HasPlaceAsync(int userId, int locationId, CancellationToken ct)
        => _db.Locations.AnyAsync(location => location.Id == locationId && location.UserId == userId, ct);

    public Task<ShiftSwap[]> BindToPlaceAsync(TeamMember member, int? locationId, DateTime now, CancellationToken ct)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            int me = member.UserId;
            int teamId = member.TeamId;

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            await _db.TeamMembers
                .Where(row => row.Id == member.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.LocationId, locationId), ct);

            ShiftSwap[] swaps = [];

            if (locationId is int bound)
            {
                IQueryable<DayShift> elsewhere = _db.DayShifts
                    .Where(entry => entry.Day!.UserId == me && entry.Shift!.LocationId != bound);

                swaps = await _db.ShiftSwaps
                    .AsNoTracking()
                    .Where(swap => swap.TeamId == teamId && swap.Status == SwapStatus.Pending)
                    .Where(swap =>
                        (swap.ProposerUserId == me && elsewhere.Any(entry => entry.Id == swap.ProposerDayShiftId))
                        || (swap.TargetUserId == me && elsewhere.Any(entry => entry.Id == swap.TargetDayShiftId)))
                    .ToArrayAsync(ct);

                int[] ids = swaps.Select(swap => swap.Id).ToArray();

                await _db.ShiftSwaps
                    .Where(swap => ids.Contains(swap.Id) && swap.Status == SwapStatus.Pending)
                    .ExecuteUpdateAsync(
                        set => set
                            .SetProperty(swap => swap.Status, SwapStatus.Cancelled)
                            .SetProperty(swap => swap.RespondedAt, now),
                        ct);

                await _db.CoverOffers
                    .Where(offer => offer.TeamId == teamId && offer.OwnerUserId == me && offer.AcceptedAt == null)
                    .Where(offer => elsewhere.Any(entry => entry.Id == offer.DayShiftId))
                    .ExecuteDeleteAsync(ct);
            }

            await transaction.CommitAsync(ct);

            return swaps;
        });
}
