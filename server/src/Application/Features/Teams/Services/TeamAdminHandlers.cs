using MediatR;

using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>Who may do what to the people in a team.</summary>
public static class TeamAdmin
{
    /// <summary>
    /// The owner takes out anybody but themselves; a manager takes out the
    /// people who are neither the owner nor a manager. Nobody takes out the
    /// owner: the team is handed on first, and then they are somebody else's
    /// to take out.
    /// </summary>
    public static bool CanRemove(Team team, int callerUserId, TeamMember target)
    {
        if (target.UserId == team.OwnerUserId) return false;

        if (callerUserId == team.OwnerUserId) return true;

        bool manages = (team.Members ?? []).Any(member => member.UserId == callerUserId && member.IsManager);

        return manages && !target.IsManager && target.UserId != callerUserId;
    }

    public static TeamMemberDto[] Members(Team team, int callerUserId)
        => (team.Members ?? [])
            .OrderByDescending(member => member.UserId == team.OwnerUserId)
            .ThenByDescending(member => member.IsManager)
            .ThenBy(member => member.DisplayName, StringComparer.CurrentCulture)
            .Select(member => new TeamMemberDto(
                member.UserId,
                member.DisplayName,
                member.Colour,
                member.UserId == team.OwnerUserId,
                member.IsManager,
                member.UserId == callerUserId,
                member.JoinedAt,
                CanRemove(team, callerUserId, member),
                member.UserId == callerUserId ? member.LocationId : null))
            .ToArray();

    public static async Task<Team> OwnedAsync(ITeamRepository teams, int teamId, int userId, string refusal, CancellationToken ct)
    {
        Team team = await teams.GetForMemberAsync(teamId, userId, ct)
            ?? throw new NotFoundException("Team does not exist.");

        if (team.OwnerUserId != userId) throw new ForbiddenException(refusal);

        return team;
    }
}

/// <summary>Everybody in the team, for anybody in it: the names are on the rota already.</summary>
public class ListMembersHandler : IRequestHandler<ListMembersDto, TeamMemberDto[]>
{
    private readonly ITeamRepository _teams;

    public ListMembersHandler(ITeamRepository teams) => _teams = teams;

    public async Task<TeamMemberDto[]> Handle(ListMembersDto request, CancellationToken ct)
    {
        Team team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct)
            ?? throw new NotFoundException("Team does not exist.");

        return TeamAdmin.Members(team, request.UserId);
    }
}

/// <summary>Taking somebody out of the team: everything leaving takes, and a new code, so the old one does not let them straight back in.</summary>
public class RemoveMemberHandler : IRequestHandler<RemoveMemberDto, TeamMemberDto[]>
{
    private readonly ITeamRepository _teams;
    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;
    private readonly IPushNotifier _push;

    public RemoveMemberHandler(ITeamRepository teams, ShifterDbContext db, AppClock clock, IPushNotifier push)
    {
        _teams = teams;
        _db = db;
        _clock = clock;
        _push = push;
    }

    public async Task<TeamMemberDto[]> Handle(RemoveMemberDto request, CancellationToken ct)
    {
        Team team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct)
            ?? throw new NotFoundException("Team does not exist.");

        TeamMember target = (team.Members ?? []).FirstOrDefault(member => member.UserId == request.MemberUserId)
            ?? throw new NotFoundException("That person is not in the team.");

        if (!TeamAdmin.CanRemove(team, request.UserId, target))
        {
            throw new ForbiddenException(target.UserId == team.OwnerUserId
                ? "Nobody takes the owner out of a team. The team is handed on first."
                : "Only the owner takes out a manager, and only the owner or a manager takes anybody out.");
        }

        // A new code before anything else: whoever was taken out may well
        // still have the old one in a chat, and the point of taking them out
        // is that they are out.
        team.InviteCode = await CreateTeamHandler.UniqueCodeAsync(_teams, ct);
        team.InviteCodeIssuedAt = _clock.UtcNow;

        await _teams.SaveAsync(ct);

        string name = team.Name;

        await TeamDeparture.RunAsync(_teams, _db, _clock, _push, team, target, null, ct);

        await _push.NotifyAsync(
            target.UserId,
            language => language switch
            {
                "ru" => ("Вас исключили из команды", $"Вы больше не в «{name}». Ваши смены в календаре остаются вашими."),
                "uk" => ("Вас виключили з команди", $"Ви більше не в «{name}». Ваші зміни в календарі лишаються вашими."),
                _ => ("You were taken out of a team", $"You are no longer in {name}. The shifts on your calendar stay yours."),
            },
            "/team",
            ct);

        Team left = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct)
            ?? throw new NotFoundException("Team does not exist.");

        return TeamAdmin.Members(left, request.UserId);
    }
}

/// <summary>Renaming the team. The owner's alone.</summary>
public class RenameTeamHandler : IRequestHandler<RenameTeamDto, TeamDto>
{
    private readonly ITeamRepository _teams;

    public RenameTeamHandler(ITeamRepository teams) => _teams = teams;

    public async Task<TeamDto> Handle(RenameTeamDto request, CancellationToken ct)
    {
        Team team = await TeamAdmin.OwnedAsync(_teams, request.TeamId, request.UserId, "Only the owner renames the team.", ct);

        team.Name = TeamRules.RequireName(request.name, "Team name");

        await _teams.SaveAsync(ct);

        return TeamRules.ToDto(team, request.UserId);
    }
}

/// <summary>Handing the team to somebody in it. They take over the code, the door and the board; the person handing it on stays as one of the crew.</summary>
public class TransferOwnershipHandler : IRequestHandler<TransferOwnershipDto, TeamDto>
{
    private readonly ITeamRepository _teams;
    private readonly IPushNotifier _push;

    public TransferOwnershipHandler(ITeamRepository teams, IPushNotifier push)
    {
        _teams = teams;
        _push = push;
    }

    public async Task<TeamDto> Handle(TransferOwnershipDto request, CancellationToken ct)
    {
        Team team = await TeamAdmin.OwnedAsync(_teams, request.TeamId, request.UserId, "Only the owner hands the team on.", ct);

        if (request.NewOwnerUserId == request.UserId)
            throw new ValidationException("The team is yours already.");

        TeamMember heir = (team.Members ?? []).FirstOrDefault(member => member.UserId == request.NewOwnerUserId)
            ?? throw new NotFoundException("That person is not in the team.");

        TeamMember previous = (team.Members ?? []).First(member => member.UserId == request.UserId);

        team.OwnerUserId = heir.UserId;

        // The new owner plans already as owner; marked a manager as well, the
        // way an heir is, so that should the team pass on again they are
        // first in line. The person handing it on is one of the crew now,
        // and the new owner decides whether they plan.
        heir.IsManager = true;
        previous.IsManager = false;

        try
        {
            await _teams.SaveAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The heir left, or the team changed hands, in between: nothing
            // was written, and reading the team again shows how it stands.
            throw new ConflictException(TeamRules.ChangedMessage, TeamRules.ChangedCode);
        }

        string name = team.Name;

        await _push.NotifyAsync(
            heir.UserId,
            language => language switch
            {
                "ru" => ("Команда теперь ваша", $"Вам передали «{name}»: код, вход и доска теперь у вас."),
                "uk" => ("Команда тепер ваша", $"Вам передали «{name}»: код, вхід і дошка тепер у вас."),
                _ => ("The team is yours now", $"{name} was handed to you: the code, the door and the board are yours."),
            },
            "/team",
            ct);

        return TeamRules.ToDto(team, request.UserId);
    }
}

/// <summary>Ending the team for everybody: the rota, the board, the pools and everything else of it. The owner's alone, and never a side effect of leaving.</summary>
public class DeleteTeamHandler : IRequestHandler<DeleteTeamDto, Unit>
{
    private readonly ITeamRepository _teams;

    public DeleteTeamHandler(ITeamRepository teams) => _teams = teams;

    public async Task<Unit> Handle(DeleteTeamDto request, CancellationToken ct)
    {
        Team team = await TeamAdmin.OwnedAsync(_teams, request.TeamId, request.UserId, "Only the owner deletes the team.", ct);

        await _teams.RemoveTeamAsync(team, ct);

        return Unit.Value;
    }
}

/// <summary>Binding the team to one of your own places, or letting it go: with a place set, only your shifts there reach the team.</summary>
public class SetPlaceHandler : IRequestHandler<SetPlaceDto, MembershipDto>
{
    private readonly ITeamRepository _teams;
    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;
    private readonly IPushNotifier _push;

    public SetPlaceHandler(ITeamRepository teams, ShifterDbContext db, AppClock clock, IPushNotifier push)
    {
        _teams = teams;
        _db = db;
        _clock = clock;
        _push = push;
    }

    public async Task<MembershipDto> Handle(SetPlaceDto request, CancellationToken ct)
    {
        Team team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct)
            ?? throw new NotFoundException("Team does not exist.");

        TeamMember member = team.Members!.First(entry => entry.UserId == request.UserId);

        // Only one of the caller's own places, looked up by owner as well as
        // id: somebody else's place answers exactly as one that does not exist.
        if (request.LocationId is int place
            && !await _db.Locations.AnyAsync(location => location.Id == place && location.UserId == request.UserId, ct))
        {
            throw new NotFoundException("That place does not exist.");
        }

        DateTime now = _clock.UtcNow;
        int me = request.UserId;
        int teamId = team.Id;

        // Binding the team to one place also takes back what was already put
        // up through it from the others: a swap still waiting on a shift of
        // another place would show the team that shift and could still be
        // agreed to, and an open offer to cover one could still be accepted.
        // One write, so the binding never lands without them going.
        ShiftSwap[] calledOff = await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            await _db.TeamMembers
                .Where(row => row.Id == member.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.LocationId, request.LocationId), ct);

            ShiftSwap[] swaps = [];

            if (request.LocationId is int bound)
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

        member.LocationId = request.LocationId;

        // The other side of each swap learns it is off, rather than finding
        // it closed with no word why.
        foreach (ShiftSwap swap in calledOff)
        {
            bool proposed = swap.ProposerUserId == me;
            int other = proposed ? swap.TargetUserId : swap.ProposerUserId;
            DateOnly kept = proposed ? swap.TargetDate : swap.ProposerDate;
            string who = member.DisplayName;

            await _push.NotifyAsync(
                other,
                language => language switch
                {
                    "ru" => ("Обмен отменён", $"{who} теперь показывает команде смены только одного места. Ваша смена {kept:dd.MM} остаётся у вас."),
                    "uk" => ("Обмін скасовано", $"{who} тепер показує команді зміни лише одного місця. Ваша зміна {kept:dd.MM} лишається у вас."),
                    _ => ("Swap called off", $"{who} now shows the team the shifts of one place only. Your shift on {kept:dd.MM} stays with you."),
                },
                "/schedule",
                ct);
        }

        return new MembershipDto(
            member.Id,
            member.DisplayName,
            member.Colour,
            member.ShareEarnings,
            member.PrivateByDefault,
            member.Trainee,
            member.TrialEndsOn,
            member.ShareGigs,
            member.LocationId);
    }
}
