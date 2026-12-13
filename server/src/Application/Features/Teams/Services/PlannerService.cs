using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Business.Services;
using Shifter.Application.Common.Repositories;
using Shifter.Domain.Entities;
using Shifter.Domain.Entities.Enums;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>The manager's board.</summary>
public sealed class PlannerService
{
    private readonly ShifterDbContext _db;
    private readonly ShiftPlacer _days;
    private readonly IPushNotifier _push;
    private readonly GigOutings _outings;
    private readonly AppClock _clock;

    public PlannerService(
        ShifterDbContext db, ShiftPlacer days, IPushNotifier push, GigOutings outings, AppClock? clock = null)
    {
        _db = db;
        _days = days;
        _push = push;
        _outings = outings;
        _clock = clock ?? new AppClock();
    }

    // ==== Access ====

    private async Task<(Team Team, TeamMember Me)> MemberAsync(int teamId, int userId, CancellationToken ct)
    {
        var team = await _db.Teams
            .Include(entry => entry.Members)
            .FirstOrDefaultAsync(entry => entry.Id == teamId, ct)
            ?? throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        // Somebody outside the team is told the team does not exist, the
        // same as on the rota and the swaps: a different answer for a team
        // that does would say which numbers are teams.
        var me = (team.Members ?? []).FirstOrDefault(member => member.UserId == userId)
            ?? throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        return (team, me);
    }

    private static bool Plans(Team team, TeamMember member) => TeamRoles.Leads(team, member.UserId);

    private async Task<(Team Team, TeamMember Me)> ManagerAsync(int teamId, int userId, CancellationToken ct)
    {
        var context = await MemberAsync(teamId, userId, ct);

        TeamRoles.RequireLead(context.Team, context.Me.UserId, "Only the owner or a manager may plan.", ErrorCodes.PlannerLeadsOnly);

        return context;
    }

    // ==== The board ====

    public async Task<PlannerBoardDto> BoardAsync(
        int teamId, int userId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (team, me) = await MemberAsync(teamId, userId, ct);
        var plans = Plans(team, me);

        var rows = await _db.PlannedAssignments
            .AsNoTracking()
            .Where(entry => entry.TeamId == teamId && entry.Date >= from && entry.Date <= to)
            // Drafts are the manager's thinking; nobody else sees them.
            .Where(entry => plans || (entry.UserId == userId && entry.Status != AssignmentStatus.Draft))
            .OrderBy(entry => entry.Date)
            .ThenBy(entry => entry.StartTime)
            .ToArrayAsync(ct);

        var members = (team.Members ?? [])
            .OrderByDescending(member => member.UserId == team.OwnerUserId)
            .ThenBy(member => member.DisplayName)
            .Select(member => new PlannerMemberDto(
                member.UserId,
                member.DisplayName,
                member.Colour,
                member.UserId == team.OwnerUserId,
                member.IsManager))
            .ToArray();

        var names = await TeamNames.OfAsync(_db, team, ct);

        return new PlannerBoardDto(
            members,
            rows.Select(entry => ToDto(entry, names)).ToArray(),
            plans,
            TeamRoles.Owns(team, userId),
            // The blocked days ride along with the board: a manager should
            // learn about a conflict while drafting, not after publishing.
            await BlocksAsync(teamId, userId, from, to, ct),
            // Only somebody who plans sees coverage: it is a statement about
            // everyone's week, and a member's board holds only their own rows,
            // so counting from it would be a confident wrong answer.
            plans ? Coverage(rows, team) : []);
    }

    // ==== Availability: the days people have said they cannot work ====

    public async Task<AvailabilityDto[]> AvailabilityAsync(
        int teamId, int userId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await MemberAsync(teamId, userId, ct);

        return await BlocksAsync(teamId, userId, from, to, ct);
    }

    /// <summary>Blocking a day, or lifting the block by sending it again.</summary>
    public async Task<AvailabilityDto[]> ToggleAvailabilityAsync(
        int teamId, int userId, AvailabilitySaveDto request, CancellationToken ct)
    {
        await MemberAsync(teamId, userId, ct);

        if (!DateOnly.TryParseExact(request.date, "yyyy-MM-dd", out var date))
            throw new ValidationException("date must be yyyy-MM-dd.", ErrorCodes.DateFormat);

        var existing = await _db.Availabilities
            .FirstOrDefaultAsync(block => block.TeamId == teamId && block.UserId == userId && block.Date == date, ct);

        if (existing is not null) _db.Availabilities.Remove(existing);
        else
            _db.Availabilities.Add(new Availability
            {
                TeamId = teamId,
                UserId = userId,
                Date = date,
                // A blocked day usually has no reason attached, and CleanTitle
                // exists to reject an empty title — passing it a null threw
                // rather than validated, so blocking a day without saying why
                // returned a 500.
                Reason = PlannerRules.CleanReason(request.reason),
            });

        await _db.SaveChangesAsync(ct);

        return await BlocksAsync(teamId, userId, date.AddDays(-31), date.AddDays(31), ct);
    }

    private async Task<AvailabilityDto[]> BlocksAsync(
        int teamId, int userId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        // Only the people in the team now. A blocked day is somebody's own
        // word, with their own reason on it, given to the crew they were part
        // of; once they have left it is nobody else's to read, least of all
        // the people who joined after them.
        var blocks = await _db.Availabilities
            .AsNoTracking()
            .Where(block => block.TeamId == teamId && block.Date >= from && block.Date <= to)
            .Where(block => _db.TeamMembers.Any(member => member.TeamId == teamId && member.UserId == block.UserId))
            .ToArrayAsync(ct);

        return blocks
            .Select(block => new AvailabilityDto(
                block.UserId,
                block.Date.ToString("yyyy-MM-dd"),
                block.Reason,
                block.UserId == userId))
            .ToArray();
    }

    // ==== The pool: one number instead of five ====

    /// <summary>The night's pool and how it divides.</summary>
    public async Task<PoolDto> PoolAsync(int teamId, int userId, DateOnly date, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, userId, ct);

        var pool = await _db.TeamPools
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.TeamId == teamId && row.Date == date, ct);

        return await SplitAsync(team, pool, date, userId, ct);
    }

    /// <summary>Entering it.</summary>
    public async Task<PoolDto> SavePoolAsync(
        int teamId, int userId, PoolSaveDto request, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, userId, ct);

        if (!DateOnly.TryParseExact(request.date, "yyyy-MM-dd", out var date))
            throw new ValidationException("date must be yyyy-MM-dd.", ErrorCodes.DateFormat);

        if (request.amount < 0m)
            throw new ValidationException("A pool cannot be negative.", ErrorCodes.MoneyNegative);

        var pool = await _db.TeamPools
            .FirstOrDefaultAsync(row => row.TeamId == teamId && row.Date == date, ct);

        if (pool is null)
        {
            pool = new TeamPool { TeamId = teamId, Date = date, Amount = request.amount };
            _db.TeamPools.Add(pool);
        }

        // Overwritten rather than argued with, and the name goes with it — a
        // corrected count is normal, and it should be obvious who corrected it.
        pool.Amount = request.amount;
        pool.EnteredByUserId = userId;
        pool.EnteredAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        return await SplitAsync(team, pool, date, userId, ct);
    }

    /// <summary>Divides the night by the shares written on each person's own shift.</summary>
    private async Task<PoolDto> SplitAsync(
        Team team,
        TeamPool? pool,
        DateOnly date,
        int userId,
        CancellationToken ct)
    {
        Dictionary<int, bool> keepsPrivate = (team.Members ?? []).ToDictionary(
            member => member.UserId, member => member.PrivateByDefault);

        int[] members = [.. keepsPrivate.Keys];

        // Somebody who bound the team to one of their places is in the pool
        // for a shift there, and for nothing they worked anywhere else that
        // night: the café's tips are not the bar's to divide.
        TeamPlaces places = TeamPlaces.Of(team.Members ?? []);
        int[] boundUsers = places.BoundUserIds;
        int[] boundPlaces = places.LocationIds;

        // Only the share and who it belongs to. No rate, no earnings, nothing
        // the rota would not already show — the pool is not somebody's wage.
        var placed = await _db.DayShifts
            .AsNoTracking()
            .Where(entry =>
                entry.Day != null
                && members.Contains(entry.Day.UserId)
                && entry.Day.Date == date
                && entry.TipSource == TipSource.Pool
                && entry.TipPoolPercent > 0m
                && (!boundUsers.Contains(entry.Day.UserId)
                    || (entry.Shift!.LocationId != null && boundPlaces.Contains(entry.Shift.LocationId.Value))))
            .Select(entry => new
            {
                entry.Day!.UserId,
                Percent = entry.TipPoolPercent ?? 0m,
                entry.TeamVisible,
                entry.Shift!.LocationId,
            })
            .ToArrayAsync(ct);

        // And that includes who was on at all. A share names a person on a
        // date, so a shift its owner keeps off the rota is left out of the
        // split for everybody but them: it used to be read straight off their
        // calendar, and said where they stood that night to the whole crew.
        var onShift = placed
            .Where(row => row.UserId == userId
                || RotaVisibility.Allows(row.TeamVisible, keepsPrivate[row.UserId]))
            .Where(row => TeamPlaces.Allows(
                (team.Members ?? []).FirstOrDefault(member => member.UserId == row.UserId), row.LocationId))
            .ToArray();

        decimal amount = pool?.Amount ?? 0m;

        var shares = onShift
            .GroupBy(row => row.UserId)
            // Somebody on a split shift has two placements and one share of the
            // night; taking the larger is the reading that matches what people
            // actually agree at work.
            .Select(group => new
            {
                UserId = group.Key,
                Percent = group.Max(row => row.Percent),
            })
            .Select(row => new PoolShareDto(
                row.UserId,
                (team.Members ?? []).FirstOrDefault(member => member.UserId == row.UserId)
                    ?.DisplayName ?? string.Empty,
                row.Percent,
                Kopecks.Round(amount * row.Percent / 100m),
                row.UserId == userId))
            .OrderByDescending(share => share.amount)
            .ThenBy(share => share.name, StringComparer.Ordinal)
            .ToArray();

        string? by = pool?.EnteredByUserId is int who
            ? (await TeamNames.OfAsync(_db, team, ct)).GetValueOrDefault(who)
            : null;

        return new PoolDto(
            date.ToString("yyyy-MM-dd"),
            amount,
            by,
            shares,
            Kopecks.Round(amount - shares.Sum(share => share.amount)));
    }

    // ==== The handover: what the shift going home knows ====

    /// <summary>One day's note plus everything the room is currently missing.</summary>
    public async Task<(HandoverDto Note, StopItemDto[] Stops)> HandoverAsync(
        int teamId, int userId, DateOnly date, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, userId, ct);

        var note = await _db.Handovers
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.TeamId == teamId && row.Date == date, ct);

        var stops = await _db.StopItems
            .AsNoTracking()
            .Where(item => item.TeamId == teamId && item.ClearedAt == null)
            .OrderBy(item => item.RaisedAt)
            .ToArrayAsync(ct);

        var names = await TeamNames.OfAsync(_db, team, ct);

        return (ToDto(note, date, names), stops.Select(item => ToDto(item, names)).ToArray());
    }

    /// <summary>Writing the note.</summary>
    public async Task<HandoverDto> WriteHandoverAsync(
        int teamId, int userId, HandoverSaveDto request, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, userId, ct);

        if (!DateOnly.TryParseExact(request.date, "yyyy-MM-dd", out var date))
            throw new ValidationException("date must be yyyy-MM-dd.", ErrorCodes.DateFormat);

        string text = (request.text ?? string.Empty).Trim();

        if (text.Length > Handover.TextMax)
            text = text[..Handover.TextMax];

        var note = await _db.Handovers
            .FirstOrDefaultAsync(row => row.TeamId == teamId && row.Date == date, ct);

        if (note is null)
        {
            note = new Handover { TeamId = teamId, Date = date };
            _db.Handovers.Add(note);
        }

        note.Text = text;
        note.UpdatedByUserId = userId;
        note.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        return ToDto(note, date, await TeamNames.OfAsync(_db, team, ct));
    }

    /// <summary>Something ran out, or something broke.</summary>
    public async Task<StopItemDto[]> RaiseStopAsync(
        int teamId, int userId, StopItemSaveDto request, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, userId, ct);

        string name = (request.name ?? string.Empty).Trim();

        if (name.Length is 0 or > StopItem.NameMax)
            throw new ValidationException($"A name of 1–{StopItem.NameMax} characters, please.", ErrorCodes.FieldLength);

        string kind = request.kind == "broken" ? "broken" : "stop";

        // The same thing twice is one thing. Raising it again while it is still
        // open would put two identical lines in front of the next shift.
        bool already = await _db.StopItems.AnyAsync(
            item => item.TeamId == teamId
                && item.ClearedAt == null
                && item.Kind == kind
                && item.Name.ToLower() == name.ToLower(),
            ct);

        if (!already)
        {
            _db.StopItems.Add(new StopItem
            {
                TeamId = teamId,
                Kind = kind,
                Name = name,
                RaisedByUserId = userId,
            });

            await _db.SaveChangesAsync(ct);
        }

        return await OpenStopsAsync(teamId, team, ct);
    }

    /// <summary>It came back, or it was fixed.</summary>
    public async Task<StopItemDto[]> ClearStopAsync(
        int teamId, int userId, int id, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, userId, ct);

        var item = await _db.StopItems
            .FirstOrDefaultAsync(row => row.Id == id && row.TeamId == teamId, ct)
            ?? throw new NotFoundException("That is not on the list.", ErrorCodes.PlannerStopMissing);

        // The row stays rather than going: how often something runs out is
        // worth knowing, and a list that deletes its own history cannot say.
        item.ClearedAt = DateTime.UtcNow;
        item.ClearedByUserId = userId;

        await _db.SaveChangesAsync(ct);

        return await OpenStopsAsync(teamId, team, ct);
    }

    private async Task<StopItemDto[]> OpenStopsAsync(int teamId, Team team, CancellationToken ct)
    {
        var stops = await _db.StopItems
            .AsNoTracking()
            .Where(item => item.TeamId == teamId && item.ClearedAt == null)
            .OrderBy(item => item.RaisedAt)
            .ToArrayAsync(ct);

        var names = await TeamNames.OfAsync(_db, team, ct);

        return stops.Select(item => ToDto(item, names)).ToArray();
    }

    private static HandoverDto ToDto(Handover? note, DateOnly date, IReadOnlyDictionary<int, string> names)
    {
        if (note is null) return new HandoverDto(date.ToString("yyyy-MM-dd"), string.Empty, null, null);

        string? by = note.UpdatedByUserId is int who ? names.GetValueOrDefault(who) : null;

        return new HandoverDto(
            note.Date.ToString("yyyy-MM-dd"),
            note.Text,
            by,
            note.UpdatedAt.ToString("O"));
    }

    private static StopItemDto ToDto(StopItem item, IReadOnlyDictionary<int, string> names) => new StopItemDto(
        item.Id,
        item.Kind,
        item.Name,
        item.RaisedByUserId is int who ? names.GetValueOrDefault(who, string.Empty) : string.Empty,
        DateOnly.FromDateTime(item.RaisedAt).ToString("yyyy-MM-dd"),
        (DateTime.UtcNow - item.RaisedAt).Days,
        item.ClearedAt is not null);

    // ==== Leave: a stretch of days that needs an answer ====

    /// <summary>Every request the caller is entitled to see: a planner sees the crew's, everybody else sees their own.</summary>
    public async Task<LeaveDto[]> LeaveAsync(int teamId, int userId, CancellationToken ct)
    {
        var (team, me) = await MemberAsync(teamId, userId, ct);
        bool plans = Plans(team, me);

        // The day where the crew works, not the server's: just after midnight
        // in Kyiv, leave that ended yesterday is over, though in UTC it is
        // still the day before.
        var today = _clock.Today;

        var requests = await _db.LeaveRequests
            .AsNoTracking()
            .Where(entry => entry.TeamId == teamId && (plans || entry.UserId == userId))
            // Somebody who has left took their unanswered requests and the
            // time off still ahead of them along: leaving deletes those. The
            // ones left behind by people who went before it did are read the
            // same way, as gone, and only leave that is over stays as history.
            .Where(entry => _db.TeamMembers.Any(member => member.TeamId == teamId && member.UserId == entry.UserId)
                || (entry.Status != LeaveStatus.Pending && entry.To < today))
            .ToArrayAsync(ct);

        return Ordered(requests, team, await TeamNames.OfAsync(_db, team, ct), userId, plans, today);
    }

    /// <summary>Asking for time off.</summary>
    public async Task<LeaveDto[]> RequestLeaveAsync(
        int teamId, int userId, LeaveSaveDto request, CancellationToken ct)
    {
        var (team, me) = await MemberAsync(teamId, userId, ct);

        if (!DateOnly.TryParseExact(request.from, "yyyy-MM-dd", out var from)
            || !DateOnly.TryParseExact(request.to, "yyyy-MM-dd", out var to))
            throw new ValidationException("from and to must be yyyy-MM-dd.", ErrorCodes.DateFormat);

        if (from > to)
            throw new ValidationException("Leave cannot end before it starts.", ErrorCodes.RangeOrder);

        if (to.DayNumber - from.DayNumber + 1 > LeaveRequest.MaxDays)
            throw new ValidationException(
                $"Leave cannot be longer than {LeaveRequest.MaxDays} days.", ErrorCodes.LeaveTooLong);

        // Only what still stands: a request waiting for an answer, or time
        // off that was given. A refused, taken back or given up one holds no
        // days, and asking for them again is the ordinary next step.
        var mine = await _db.LeaveRequests
            .Where(entry => entry.TeamId == teamId
                && entry.UserId == userId
                && (entry.Status == LeaveStatus.Pending || entry.Status == LeaveStatus.Approved))
            .ToArrayAsync(ct);

        // Two rows asking for the same fortnight is not two requests — it is
        // one request nobody can answer cleanly, and a manager approving the
        // wrong one would leave the other waiting forever.
        if (mine.Any(entry => LeaveRules.Overlaps(entry, from, to)))
            throw new ValidationException("You have already asked for some of those days.", ErrorCodes.LeaveOverlap);

        _db.LeaveRequests.Add(new LeaveRequest
        {
            TeamId = teamId,
            UserId = userId,
            From = from,
            To = to,
            Reason = LeaveRules.CleanReason(request.reason),
        });

        await _db.SaveChangesAsync(ct);

        return await LeaveAsync(teamId, userId, ct);
    }

    /// <summary>Answering one. Only a planner may, never their own, and only once: an answer given is changed by taking it back, which leaves a trace, not by answering again.</summary>
    public async Task<LeaveDto[]> DecideLeaveAsync(
        int teamId, int userId, int id, LeaveDecisionDto decision, CancellationToken ct)
    {
        var (team, _) = await ManagerAsync(teamId, userId, ct);

        var request = await CrewRequestAsync(team, id, ct);

        // Approving your own holiday is not a decision, it is a note to self —
        // and it would let one manager quietly empty a Saturday.
        if (request.UserId == userId)
            throw new ForbiddenException("Somebody else has to answer your own request.", ErrorCodes.LeaveOwn);

        if (request.Status != LeaveStatus.Pending)
            throw new ConflictException("That request has already been answered.", LeaveRules.AnsweredCode);

        var status = decision.approve ? LeaveStatus.Approved : LeaveStatus.Declined;
        var now = DateTime.UtcNow;
        var note = LeaveRules.CleanReason(decision.note);

        // Only while it is still waiting: two planners answering at once do
        // not both get to, and the second is told it has been answered.
        int answered = await _db.LeaveRequests
            .Where(entry => entry.Id == request.Id && entry.Status == LeaveStatus.Pending)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(entry => entry.Status, status)
                    .SetProperty(entry => entry.DecidedByUserId, (int?)userId)
                    .SetProperty(entry => entry.DecidedAt, (DateTime?)now)
                    .SetProperty(entry => entry.DecisionNote, note),
                ct);

        if (answered == 0)
            throw new ConflictException("That request has already been answered.", LeaveRules.AnsweredCode);

        var span = LeaveRules.Span(request);

        await _push.NotifyAsync(
            request.UserId,
            language => (decision.approve, language) switch
            {
                (true, "ru") => ("Отпуск одобрен", $"{span}: отдыхайте."),
                (true, "uk") => ("Відпустку схвалено", $"{span}: відпочивайте."),
                (true, _) => ("Time off approved", $"{span}: enjoy it."),
                (false, "ru") => ("Отпуск не одобрили", note is null ? span : $"{span}: {note}"),
                (false, "uk") => ("Відпустку не схвалили", note is null ? span : $"{span}: {note}"),
                (false, _) => ("Time off declined", note is null ? span : $"{span}: {note}"),
            },
            "/schedule",
            ct);

        return await LeaveAsync(teamId, userId, ct);
    }

    /// <summary>Taking back time off already approved. Only a planner, never on their own, and always with a reason: the row stays, says who took it back and why, and the person is told.</summary>
    public async Task<LeaveDto[]> RevokeLeaveAsync(
        int teamId, int userId, int id, LeaveRevokeDto revoke, CancellationToken ct)
    {
        var (team, _) = await ManagerAsync(teamId, userId, ct);

        var request = await CrewRequestAsync(team, id, ct);

        if (request.UserId == userId)
            throw new ForbiddenException("Somebody else has to answer your own request.", ErrorCodes.LeaveOwn);

        var note = LeaveRules.CleanReason(revoke?.note)
            ?? throw new ValidationException("Say why the time off is taken back.", ErrorCodes.LeaveReason);

        var now = _clock.UtcNow;

        if (LeaveRules.Over(request, _clock.Today))
            throw new ConflictException(LeaveRules.PastMessage, LeaveRules.PastCode);

        int revoked = await _db.LeaveRequests
            .Where(entry => entry.Id == request.Id && entry.Status == LeaveStatus.Approved)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(entry => entry.Status, LeaveStatus.Revoked)
                    .SetProperty(entry => entry.DecidedByUserId, (int?)userId)
                    .SetProperty(entry => entry.DecidedAt, (DateTime?)now)
                    .SetProperty(entry => entry.DecisionNote, note),
                ct);

        if (revoked == 0)
            throw new ConflictException("Only approved time off can be taken back.", LeaveRules.AnsweredCode);

        var span = LeaveRules.Span(request);

        await _push.NotifyAsync(
            request.UserId,
            language => language switch
            {
                "ru" => ("Отпуск отменили", $"{span}: {note}"),
                "uk" => ("Відпустку скасували", $"{span}: {note}"),
                _ => ("Time off taken back", $"{span}: {note}"),
            },
            "/schedule",
            ct);

        return await LeaveAsync(teamId, userId, ct);
    }

    /// <summary>Withdrawing your own request: gone while it waits, marked withdrawn once approved so the planner sees the holiday is off.</summary>
    public async Task<LeaveDto[]> WithdrawLeaveAsync(
        int teamId, int userId, int id, CancellationToken ct)
    {
        var (team, me) = await MemberAsync(teamId, userId, ct);

        var request = await _db.LeaveRequests
            .FirstOrDefaultAsync(entry => entry.Id == id && entry.TeamId == teamId, ct)
            ?? throw new NotFoundException("That request does not exist.", ErrorCodes.LeaveMissing);

        // Nobody takes back somebody else's request, however senior: an
        // approval is undone by revoking it, with a reason, not by deleting
        // the row and the decision with it.
        if (request.UserId != userId)
            throw new ForbiddenException("That request is not yours.", ErrorCodes.LeaveForeign);

        switch (request.Status)
        {
            case LeaveStatus.Pending:
            {
                // Nobody has answered it, so there is nothing to keep. Only
                // while it is still waiting: an answer landing at this moment
                // stands, and the person is told it did.
                int gone = await _db.LeaveRequests
                    .Where(entry => entry.Id == request.Id && entry.Status == LeaveStatus.Pending)
                    .ExecuteDeleteAsync(ct);

                if (gone == 0)
                    throw new ConflictException("That request has already been answered.", LeaveRules.AnsweredCode);

                break;
            }

            case LeaveStatus.Approved:
            {
                if (LeaveRules.Over(request, _clock.Today))
                    throw new ConflictException(LeaveRules.PastMessage, LeaveRules.PastCode);

                int given = await _db.LeaveRequests
                    .Where(entry => entry.Id == request.Id && entry.Status == LeaveStatus.Approved)
                    .ExecuteUpdateAsync(set => set.SetProperty(entry => entry.Status, LeaveStatus.Withdrawn), ct);

                if (given == 0)
                    throw new ConflictException("That request has already been answered.", LeaveRules.AnsweredCode);

                // Whoever approved it planned around it, and hears it is off,
                // while they are still in the team to plan.
                if (request.DecidedByUserId is int planner
                    && planner != userId
                    && (team.Members ?? []).Any(member => member.UserId == planner))
                {
                    var span = LeaveRules.Span(request);
                    var who = me.DisplayName;

                    await _push.NotifyAsync(
                        planner,
                        language => language switch
                        {
                            "ru" => ("Отпуск отменён", $"{who} не берёт отпуск {span}."),
                            "uk" => ("Відпустку скасовано", $"{who} не бере відпустку {span}."),
                            _ => ("Time off called off", $"{who} is not taking {span} off after all."),
                        },
                        "/schedule",
                        ct);
                }

                break;
            }

            default:
                // Refused, taken back or already given up: it is history, and
                // stays as it is.
                throw new ConflictException("That request is already closed.", LeaveRules.AnsweredCode);
        }

        return await LeaveAsync(teamId, userId, ct);
    }

    /// <summary>A request in this team by somebody still in it. One left behind by somebody who has gone is not there to answer.</summary>
    private async Task<LeaveRequest> CrewRequestAsync(Team team, int id, CancellationToken ct)
    {
        var request = await _db.LeaveRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(entry => entry.Id == id && entry.TeamId == team.Id, ct)
            ?? throw new NotFoundException("That request does not exist.", ErrorCodes.LeaveMissing);

        if ((team.Members ?? []).All(member => member.UserId != request.UserId))
            throw new ConflictException(TeamRules.LeftMessage, TeamRules.LeftCode);

        return request;
    }

    private static LeaveDto[] Ordered(
        LeaveRequest[] requests, Team team, IReadOnlyDictionary<int, string> names, int userId, bool plans, DateOnly today)
    {
        bool Here(int who) => (team.Members ?? []).Any(member => member.UserId == who);

        // Approved time off can be taken back only while some of it is still ahead.
        bool Open(LeaveRequest entry) => entry.Status == LeaveStatus.Approved && !LeaveRules.Over(entry, today);

        return requests
            // Waiting first: that is the list somebody has to act on. Then by
            // when the leave starts, because the soonest one is the most
            // expensive to leave unanswered.
            .OrderBy(entry => entry.Status == LeaveStatus.Pending ? 0 : 1)
            .ThenBy(entry => entry.From)
            .Select(entry => new LeaveDto(
                entry.Id,
                entry.UserId,
                names.GetValueOrDefault(entry.UserId, string.Empty),
                entry.From.ToString("yyyy-MM-dd"),
                entry.To.ToString("yyyy-MM-dd"),
                entry.Days,
                entry.Reason,
                entry.Status.ToString().ToLowerInvariant(),
                entry.DecidedByUserId is int by ? names.GetValueOrDefault(by, string.Empty) : null,
                entry.DecidedAt?.ToString("yyyy-MM-dd"),
                entry.DecisionNote,
                entry.UserId == userId,
                // Nobody answers their own, however senior they are.
                plans && entry.UserId != userId && entry.Status == LeaveStatus.Pending && Here(entry.UserId),
                plans && entry.UserId != userId && Open(entry) && Here(entry.UserId),
                entry.UserId == userId && (entry.Status == LeaveStatus.Pending || Open(entry))))
            .ToArray();
    }

    private static string RoleName(PlanRole role) =>
        role == PlanRole.Unset ? string.Empty : role.ToString().ToLowerInvariant();

    /// <summary>What each day is covered by: the people in the team, and nobody who has left it.</summary>
    private static CoverageDayDto[] Coverage(PlannedAssignment[] rows, Team team) => rows
        .Where(entry => entry.Status != AssignmentStatus.Declined)
        // A row naming somebody who has gone is a slot nobody is coming to,
        // and counting it would tell the planner the day is covered when it is not.
        .Where(entry => (team.Members ?? []).Any(member => member.UserId == entry.UserId))
        .GroupBy(entry => entry.Date)
        .OrderBy(group => group.Key)
        .Select(group => new CoverageDayDto(
            group.Key.ToString("yyyy-MM-dd"),
            group
                .Where(entry => entry.Role != PlanRole.Unset)
                .GroupBy(entry => entry.Role)
                .OrderBy(role => role.Key)
                .Select(role => new CoverageRoleDto(RoleName(role.Key), role.Count()))
                .ToArray(),
            group.Count(entry => entry.Role == PlanRole.Unset)))
        .ToArray();

    private static AssignmentDto ToDto(PlannedAssignment entry, IReadOnlyDictionary<int, string> names)
        => new(
            entry.Id,
            entry.UserId,
            names.GetValueOrDefault(entry.UserId, "?"),
            entry.Date.ToString("yyyy-MM-dd"),
            entry.Title,
            entry.StartTime.ToString("HH:mm"),
            entry.EndTime.ToString("HH:mm"),
            entry.Note,
            entry.Status.ToString().ToLowerInvariant(),
            RoleName(entry.Role));

    // ==== Handing a slot out ====

    /// <summary>Fills one slot with the people who can take it, fewest planned hours first.</summary>
    public async Task<FillResultDto> FillAsync(
        int teamId, int userId, FillSlotDto request, CancellationToken ct)
    {
        var (team, _) = await ManagerAsync(teamId, userId, ct);

        var (date, start, end) = PlannerRules.ParseSlot(request.date, request.start, request.end);
        var title = PlannerRules.CleanTitle(request.title);
        var role = PlannerRules.ParseRole(request.role);

        if (request.count is < 1 or > 20)
            throw new ValidationException("От одного до двадцати человек за раз.", ErrorCodes.PlannerPeopleRange);

        // The week the day sits in: hours are balanced across it, because
        // "fair" over a fortnight is not what anybody argues about.
        var monday = date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        var sunday = monday.AddDays(6);

        var week = await _db.PlannedAssignments
            .AsNoTracking()
            .Where(entry => entry.TeamId == teamId
                && entry.Date >= monday
                && entry.Date <= sunday
                && entry.Status != AssignmentStatus.Declined)
            .ToArrayAsync(ct);

        var blocked = await _db.Availabilities
            .AsNoTracking()
            .Where(entry => entry.TeamId == teamId && entry.Date == date)
            .Select(entry => entry.UserId)
            .ToArrayAsync(ct);

        // Approved leave keeps somebody off the day as firmly as a blocked one.
        // A request still waiting does not: planning around a question is how
        // people end up with neither the shift nor the holiday.
        var onLeave = await _db.LeaveRequests
            .AsNoTracking()
            .Where(entry => entry.TeamId == teamId
                && entry.Status == LeaveStatus.Approved
                && entry.From <= date
                && entry.To >= date)
            .Select(entry => entry.UserId)
            .ToArrayAsync(ct);

        var busy = week
            .Where(entry => entry.Date == date)
            .Select(entry => entry.UserId)
            .ToHashSet();

        var hours = week
            .GroupBy(entry => entry.UserId)
            .ToDictionary(group => group.Key, group => group.Sum(entry => Span(entry)));

        var candidates = (team.Members ?? [])
            .Where(member => !blocked.Contains(member.UserId)
                && !onLeave.Contains(member.UserId)
                && !busy.Contains(member.UserId))
            // Fewest planned hours first, then by name so the same week laid
            // out twice comes out the same way.
            .OrderBy(member => hours.GetValueOrDefault(member.UserId, 0d))
            .ThenBy(member => member.DisplayName, StringComparer.Ordinal)
            .Take(request.count)
            .ToArray();

        var names = (team.Members ?? []).ToDictionary(
            member => member.UserId, member => member.DisplayName);

        List<PlannedAssignment> placed = [];

        foreach (var member in candidates)
        {
            var entry = new PlannedAssignment
            {
                TeamId = teamId,
                UserId = member.UserId,
                CreatedByUserId = userId,
                Date = date,
                Title = title,
                StartTime = start,
                EndTime = end,
                Role = role,
            };

            _db.PlannedAssignments.Add(entry);
            placed.Add(entry);
        }

        if (placed.Count > 0) await _db.SaveChangesAsync(ct);

        var missing = request.count - placed.Count;

        return new FillResultDto(
            placed.Select(entry => ToDto(entry, names)).ToArray(),
            request.count,
            missing <= 0
                ? null
                : blocked.Length + onLeave.Length + busy.Count > 0
                    // Naming the reasons is the point of the line: "не хватило"
                    // on its own reads as a bug in the app rather than a fact
                    // about the crew.
                    ? $"Не хватило {missing} — остальные заняты в этот день, в отпуске или отметили «не могу»."
                    : $"Не хватило {missing} — в команде меньше людей.");
    }

    /// <summary>Hours of one cell, wrapping past midnight.</summary>
    private static double Span(PlannedAssignment entry)
    {
        var span = entry.EndTime - entry.StartTime;

        return (span < TimeSpan.Zero ? span + TimeSpan.FromDays(1) : span).TotalHours;
    }

    // ==== Drafting ====

    public async Task<AssignmentDto> SaveAsync(
        int teamId, int userId, int? id, AssignmentSaveDto request, CancellationToken ct)
    {
        var (team, _) = await ManagerAsync(teamId, userId, ct);

        var (date, start, end) = PlannerRules.ParseSlot(request.date, request.start, request.end);
        var title = PlannerRules.CleanTitle(request.title);

        if ((team.Members ?? []).All(member => member.UserId != request.user_id))
            throw new ValidationException("That person is not in the team.", ErrorCodes.TeamNotMember);

        // One person cannot stand on two overlapping shifts. Said with both
        // titles, so the manager sees the collision instead of hunting it —
        // and decided by the manager, never merged silently.
        var clash = await _db.PlannedAssignments.AsNoTracking()
            .Where(row => row.TeamId == teamId
                && row.UserId == request.user_id
                && row.Date == date
                && row.Id != (id ?? 0))
            .ToArrayAsync(ct);

        foreach (var other in clash)
        {
            // Minutes from midnight, because TimeOnly wraps at 24h and an
            // overnight end «02:00» must read as 26:00 to be after 23:00.
            static (int From, int To) Span(TimeOnly begins, TimeOnly ends)
            {
                var from = begins.Hour * 60 + begins.Minute;
                var to = ends.Hour * 60 + ends.Minute;

                return (from, to <= from ? to + 1440 : to);
            }

            var (mineFrom, mineTo) = Span(start, end);
            var (theirFrom, theirTo) = Span(other.StartTime, other.EndTime);

            if (mineFrom < theirTo && theirFrom < mineTo)
                throw new ConflictException(
                    $"Пересечение: «{title}» {start:HH\\:mm}–{end:HH\\:mm} наезжает на «{other.Title}» {other.StartTime:HH\\:mm}–{other.EndTime:HH\\:mm}.", ErrorCodes.PlannerOverlap);
        }

        PlannedAssignment entry;

        if (id is int existingId)
        {
            entry = await _db.PlannedAssignments
                .FirstOrDefaultAsync(row => row.Id == existingId && row.TeamId == teamId, ct)
                ?? throw new NotFoundException("Assignment does not exist.", ErrorCodes.PlannerAssignmentMissing);

            // A published question cannot be quietly rewritten under the
            // person; retract it (delete) and draft again.
            if (entry.Status != AssignmentStatus.Draft)
                throw new ConflictException("Only drafts can be edited.", ErrorCodes.PlannerNotDraft);

            entry.UserId = request.user_id;
            entry.Date = date;
            entry.Title = title;
            entry.StartTime = start;
            entry.EndTime = end;
            entry.Note = PlannerRules.CleanNote(request.note);
            entry.Role = PlannerRules.ParseRole(request.role);
        }
        else
        {
            entry = new PlannedAssignment
            {
                TeamId = teamId,
                UserId = request.user_id,
                CreatedByUserId = userId,
                Date = date,
                Title = title,
                StartTime = start,
                EndTime = end,
                Note = PlannerRules.CleanNote(request.note),
                Role = PlannerRules.ParseRole(request.role),
            };
            _db.PlannedAssignments.Add(entry);
        }

        await _db.SaveChangesAsync(ct);

        var names = (team.Members ?? []).ToDictionary(member => member.UserId, member => member.DisplayName);

        return ToDto(entry, names);
    }

    public async Task DeleteAsync(int teamId, int userId, int id, CancellationToken ct)
    {
        var (team, _) = await ManagerAsync(teamId, userId, ct);

        var entry = await _db.PlannedAssignments
            .FirstOrDefaultAsync(row => row.Id == id && row.TeamId == teamId, ct)
            ?? throw new NotFoundException("Assignment does not exist.", ErrorCodes.PlannerAssignmentMissing);

        var wasPublished = entry.Status is AssignmentStatus.Published;
        var holder = entry.UserId;
        var when = $"{entry.Date:dd.MM} · {entry.StartTime:HH\\:mm}–{entry.EndTime:HH\\:mm}";
        var title = entry.Title;

        _db.PlannedAssignments.Remove(entry);
        await _db.SaveChangesAsync(ct);

        // Taking back a question that was already asked deserves a word, to
        // somebody still in the team: a plan changing in a team they have
        // left is no longer theirs to hear about.
        if (wasPublished && (team.Members ?? []).Any(member => member.UserId == holder))
        {
            await _push.NotifyAsync(
                holder,
                language => language switch
                {
                    "ru" => ("Смену сняли", $"«{title}» {when} больше не ваша — план изменился."),
                    "uk" => ("Зміну зняли", $"«{title}» {when} більше не ваша — план змінився."),
                    _ => ("Assignment withdrawn", $"“{title}” {when} is off — the plan changed."),
                },
                "/schedule",
                ct);
        }
    }

    // ==== Publishing ====

    public async Task<PublishResultDto> PublishAsync(
        int teamId, int userId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await ManagerAsync(teamId, userId, ct);

        // Only what is planned for people in the team. A draft left behind
        // by somebody who has gone asks a question nobody can answer and
        // would send it after them; it stays the planner's thought.
        var drafts = await _db.PlannedAssignments
            .Where(entry => entry.TeamId == teamId
                && entry.Status == AssignmentStatus.Draft
                && entry.Date >= from
                && entry.Date <= to)
            .Where(entry => _db.TeamMembers.Any(member => member.TeamId == teamId && member.UserId == entry.UserId))
            .ToListAsync(ct);

        if (drafts.Count == 0) return new PublishResultDto(0, 0);

        var now = DateTime.UtcNow;

        foreach (var entry in drafts)
        {
            entry.Status = AssignmentStatus.Published;
            entry.PublishedAt = now;
        }

        await _db.SaveChangesAsync(ct);

        // One push per person, not one per cell: "your week is up" beats
        // seven buzzes in a row.
        foreach (var group in drafts.GroupBy(entry => entry.UserId))
        {
            var count = group.Count();
            var span = $"{from:dd.MM}–{to:dd.MM}";

            await _push.NotifyAsync(
                group.Key,
                language => language switch
                {
                    "ru" => ("Вам предложили смены", $"{count} на {span}. Откройте график, чтобы принять."),
                    "uk" => ("Вам запропонували зміни", $"{count} на {span}. Відкрийте графік, щоб прийняти."),
                    _ => ("Shifts proposed to you", $"{count} for {span}. Open the rota to accept."),
                },
                "/schedule",
                ct);
        }

        return new PublishResultDto(drafts.Count, drafts.Select(entry => entry.UserId).Distinct().Count());
    }

    /// <summary>Copies last week's board into the week starting at <paramref name="weekStart"/>, as fresh drafts.</summary>
    public async Task<CopyWeekResultDto> CopyWeekAsync(
        int teamId, int userId, DateOnly weekStart, CancellationToken ct)
    {
        var (team, _) = await ManagerAsync(teamId, userId, ct);

        var sourceStart = weekStart.AddDays(-7);
        var sourceEnd = weekStart.AddDays(-1);
        var targetEnd = weekStart.AddDays(6);

        var source = await _db.PlannedAssignments
            .Where(entry => entry.TeamId == teamId
                && entry.Date >= sourceStart
                && entry.Date <= sourceEnd)
            .ToListAsync(ct);

        var taken = (await _db.PlannedAssignments
            .Where(entry => entry.TeamId == teamId
                && entry.Date >= weekStart
                && entry.Date <= targetEnd)
            .Select(entry => new { entry.UserId, entry.Date })
            .ToListAsync(ct))
            .Select(cell => (cell.UserId, cell.Date))
            .ToHashSet();

        var members = (team.Members ?? []).Select(member => member.UserId).ToHashSet();
        var copied = 0;

        foreach (var entry in source)
        {
            var date = entry.Date.AddDays(7);

            if (!members.Contains(entry.UserId) || taken.Contains((entry.UserId, date))) continue;

            _db.PlannedAssignments.Add(new PlannedAssignment
            {
                TeamId = teamId,
                UserId = entry.UserId,
                CreatedByUserId = userId,
                Date = date,
                Title = entry.Title,
                StartTime = entry.StartTime,
                EndTime = entry.EndTime,
                // Through the same cleaning as a note typed today: one saved
                // before the cleaning applied to new cells is not carried on
                // into every week after it.
                Note = PlannerRules.CleanNote(entry.Note),
                Role = entry.Role,
            });
            copied++;
        }

        if (copied > 0) await _db.SaveChangesAsync(ct);

        return new CopyWeekResultDto(copied);
    }

    // ==== The person's side ====

    public async Task<AssignmentDto[]> MineAsync(int teamId, int userId, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, userId, ct);

        // The app's own day, as the rest of the planner reads it: by the
        // calendar in UTC, last night's shifts were still ahead for the hours
        // after midnight in Kyiv, and the list opened on yesterday.
        var today = _clock.Today;

        var rows = await _db.PlannedAssignments
            .AsNoTracking()
            .Where(entry => entry.TeamId == teamId
                && entry.UserId == userId
                && entry.Status == AssignmentStatus.Published
                && entry.Date >= today)
            .OrderBy(entry => entry.Date)
            .ToArrayAsync(ct);

        var names = (team.Members ?? []).ToDictionary(member => member.UserId, member => member.DisplayName);

        return rows.Select(entry => ToDto(entry, names)).ToArray();
    }

    public async Task<AssignmentDto> AcceptAsync(
        int teamId, int userId, int id, int templateId, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, userId, ct);

        var entry = await OwnPublishedAsync(teamId, userId, id, ct);

        var template = await _db.Shifts
            .AsNoTracking()
            .FirstOrDefaultAsync(shift => shift.Id == templateId && shift.UserId == userId && !shift.Archived, ct)
            ?? throw new NotFoundException("That shift template is not yours.", ErrorCodes.ShiftMissing);

        // The assignment plans time; the person's own template prices it.
        var placement = DayShift.From(template, worked: false, entry.Date);

        placement.StartTime = entry.StartTime;
        placement.EndTime = entry.EndTime;
        // Bare FK only: the untracked template riding the navigation would be
        // INSERTed as a brand-new Shift with an existing key.
        placement.Shift = null;

        await _days.PlaceAsync(userId, entry.Date, placement, new MergeTerms(PlanOnly: true), "assignment", ct);

        entry.Status = AssignmentStatus.Accepted;
        entry.RespondedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await AnswerAsync(entry, team, accepted: true, ct);

        var names = (team.Members ?? []).ToDictionary(member => member.UserId, member => member.DisplayName);

        return ToDto(entry, names);
    }

    public async Task<AssignmentDto> DeclineAsync(int teamId, int userId, int id, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, userId, ct);
        var entry = await OwnPublishedAsync(teamId, userId, id, ct);

        entry.Status = AssignmentStatus.Declined;
        entry.RespondedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await AnswerAsync(entry, team, accepted: false, ct);

        var names = (team.Members ?? []).ToDictionary(member => member.UserId, member => member.DisplayName);

        return ToDto(entry, names);
    }

    private async Task<PlannedAssignment> OwnPublishedAsync(
        int teamId, int userId, int id, CancellationToken ct)
    {
        var entry = await _db.PlannedAssignments
            .FirstOrDefaultAsync(row => row.Id == id && row.TeamId == teamId, ct)
            ?? throw new NotFoundException("Assignment does not exist.", ErrorCodes.PlannerAssignmentMissing);

        if (entry.UserId != userId)
            throw new ForbiddenException("That assignment is not yours to answer.", ErrorCodes.PlannerAssignmentForeign);

        if (entry.Status != AssignmentStatus.Published)
            throw new ConflictException("That assignment is not open for an answer.", ErrorCodes.PlannerAssignmentClosed);

        return entry;
    }

    /// <summary>The planner hears the answer; a hole needs replanning fast.</summary>
    private async Task AnswerAsync(PlannedAssignment entry, Team team, bool accepted, CancellationToken ct)
    {
        var who = (team.Members ?? [])
            .FirstOrDefault(member => member.UserId == entry.UserId)?.DisplayName ?? "?";
        var when = $"{entry.Date:dd.MM} · {entry.StartTime:HH\\:mm}–{entry.EndTime:HH\\:mm}";

        // Nobody to tell if the planner has since deleted their account. The
        // assignment itself stays; only the name attached to it is gone.
        if (entry.CreatedByUserId is not int planner) return;

        // Nor if they have left the team: who turned down which evening is
        // the team's business, and they are no longer in it.
        if ((team.Members ?? []).All(member => member.UserId != planner)) return;

        await _push.NotifyAsync(
            planner,
            language => (accepted, language) switch
            {
                (true, "ru") => ("Смена принята", $"{who}: «{entry.Title}» {when} — в календаре."),
                (true, "uk") => ("Зміну прийнято", $"{who}: «{entry.Title}» {when} — у календарі."),
                (true, _) => ("Assignment accepted", $"{who}: “{entry.Title}” {when} is on their calendar."),
                (false, "ru") => ("Отказ от смены", $"{who} не берёт «{entry.Title}» {when}. Нужна замена."),
                (false, "uk") => ("Відмова від зміни", $"{who} не бере «{entry.Title}» {when}. Потрібна заміна."),
                (false, _) => ("Assignment declined", $"{who} will not take “{entry.Title}” {when}. Replan it."),
            },
            "/schedule",
            ct);
    }

    // ==== Roles ====

    public async Task SetManagerAsync(int teamId, int callerId, int memberUserId, bool isManager, CancellationToken ct)
    {
        var (team, _) = await MemberAsync(teamId, callerId, ct);

        // Handing out the board is the owner's alone — a manager who could
        // mint managers effectively owns the team.
        TeamRoles.RequireOwner(team, callerId, "Only the owner hands out the board.", ErrorCodes.TeamOwnerOnly);

        if (memberUserId == team.OwnerUserId)
            throw new ValidationException("The owner already plans.", ErrorCodes.PlannerOwnerPlans);

        var member = (team.Members ?? []).FirstOrDefault(entry => entry.UserId == memberUserId)
            ?? throw new NotFoundException("That person is not in the team.", ErrorCodes.TeamNotMember);

        member.IsManager = isManager;
        await _db.SaveChangesAsync(ct);
    }

    public sealed record WhoRow(int UserId, string Name, string Colour, string? Detail, bool Trainee = false);

    public sealed record WhoRead(WhoRow[] Free, WhoRow[] Busy, WhoRow[] Away, WhoRow[] Out);

    /// <summary>The day's cast, three ways: who can be asked, who already stands, who said they cannot.</summary>
    public async Task<WhoRead> WhoAsync(int teamId, int userId, DateOnly date, CancellationToken ct)
    {
        var (team, _) = await ManagerAsync(teamId, userId, ct);

        var members = team.Members ?? [];

        var standing = await _db.PlannedAssignments.AsNoTracking()
            .Where(row => row.TeamId == teamId && row.Date == date)
            .ToArrayAsync(ct);

        var away = await _db.Availabilities.AsNoTracking()
            .Where(row => row.TeamId == teamId && row.Date == date)
            .ToArrayAsync(ct);

        // A member who took a gig that day has their hands full even though
        // no assignment and no availability row says so. The same outings the
        // rota grid shows, read in the same place: one this panel may not see
        // leaves its person among the free, where a name missing from every
        // pile would have told the planner as much as the outing itself.
        // The planner's own outing counts for the planner, shown to the crew
        // or not: they are not free while they are working elsewhere.
        GigOuting[] outings = await _outings.ForCrewAsync(members, date, date, ct, userId);

        var busyIds = standing.Select(row => row.UserId).ToHashSet();
        var awayIds = away.Select(row => row.UserId).ToHashSet();
        var outIds = outings.Select(row => row.UserId).ToHashSet();

        WhoRow Row(TeamMember member, string? detail) =>
            new(member.UserId, member.DisplayName, member.Colour, detail, member.Trainee);

        return new WhoRead(
            [.. members
                .Where(member => !busyIds.Contains(member.UserId)
                    && !awayIds.Contains(member.UserId)
                    && !outIds.Contains(member.UserId))
                .Select(member => Row(member, null))],
            [.. members
                .Where(member => busyIds.Contains(member.UserId))
                .Select(member => Row(
                    member,
                    string.Join(", ", standing
                        .Where(row => row.UserId == member.UserId)
                        .Select(row => $"{row.Title} {row.StartTime:HH\\:mm}–{row.EndTime:HH\\:mm}"))))],
            [.. members
                .Where(member => awayIds.Contains(member.UserId))
                .Select(member => Row(
                    member,
                    away.First(row => row.UserId == member.UserId).Reason))],
            [.. members
                .Where(member => outIds.Contains(member.UserId) && !busyIds.Contains(member.UserId))
                .Select(member => Row(
                    member,
                    string.Join(", ", outings
                        .Where(row => row.UserId == member.UserId)
                        .Select(row => $"{row.Start:HH\\:mm}–{row.End:HH\\:mm}"))))]);
    }
}

/// <summary>The board's pure rules, kept out of the service for the tests.</summary>
public static class PlannerRules
{
    public const int TitleMax = 60;

    /// <summary>The station, or Unset where nobody said. Never guessed from a title.</summary>
    public static PlanRole ParseRole(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "bar" => PlanRole.Bar,
        "kitchen" => PlanRole.Kitchen,
        "floor" => PlanRole.Floor,
        "host" => PlanRole.Host,
        "support" => PlanRole.Support,
        "manager" => PlanRole.Manager,
        _ => PlanRole.Unset,
    };

    public static (DateOnly Date, TimeOnly Start, TimeOnly End) ParseSlot(
        string date, string start, string end)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out var day))
            throw new ValidationException("The date looks wrong.", ErrorCodes.DateFormat);

        if (!TimeOnly.TryParseExact(start, "HH:mm", out var from)
            || !TimeOnly.TryParseExact(end, "HH:mm", out var to))
            throw new ValidationException("Times must be HH:mm.", ErrorCodes.TimeFormat);

        // Equal edges plan nothing; end before start is an overnight and fine.
        if (from == to)
            throw new ValidationException("The shift must last some time.", ErrorCodes.TimeSame);

        return (day, from, to);
    }

    /// <summary>An optional note beside a blocked day.</summary>
    public const int NoteMax = 500;

    public static string? CleanReason(string? reason)
    {
        var cleaned = reason?.Trim();

        if (string.IsNullOrEmpty(cleaned)) return null;

        return cleaned.Length <= TitleMax ? cleaned : cleaned[..TitleMax];
    }

    /// <summary>The note on an assignment.</summary>
    public static string? CleanNote(string? note)
    {
        var cleaned = note?.Trim();

        if (string.IsNullOrEmpty(cleaned)) return null;

        return cleaned.Length <= NoteMax ? cleaned : cleaned[..NoteMax];
    }

    public static string CleanTitle(string title)
    {
        var cleaned = title.Trim();

        if (cleaned.Length is < 1 or > TitleMax)
            throw new ValidationException($"The title must be 1–{TitleMax} characters.", ErrorCodes.FieldLength);

        return cleaned;
    }

}
