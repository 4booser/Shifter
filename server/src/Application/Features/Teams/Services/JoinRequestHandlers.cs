using MediatR;

using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Push;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>The door of a team that lets people in by hand: who is waiting at it, and who opens it.</summary>
internal static class JoinDoor
{
    /// <summary>The team, for somebody who may open its door. Anybody outside the team is told it does not exist, the same as on every other route of a team; a member who may not open it is told so.</summary>
    public static async Task<Team> LettingAsync(ITeamRepository teams, int teamId, int userId, CancellationToken ct)
    {
        Team team = await teams.GetForMemberAsync(teamId, userId, ct)
            ?? throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        if (!TeamRules.LetsIn(team, userId))
            throw new ForbiddenException("Only the owner or a manager can let people in.", ErrorCodes.TeamManagersOnly);

        return team;
    }

    public static async Task<JoinRequestDto[]> WaitingAsync(ShifterDbContext db, int teamId, CancellationToken ct)
        => await db.TeamJoinRequests
            .AsNoTracking()
            .Where(row => row.TeamId == teamId)
            .OrderBy(row => row.RequestedAt)
            .ThenBy(row => row.Id)
            .Select(row => new JoinRequestDto(row.Id, row.DisplayName, row.RequestedAt))
            .ToArrayAsync(ct);
}

/// <summary>Turning the door on or off. The owner's alone, like the code itself.</summary>
public class SetJoinApprovalHandler : IRequestHandler<SetJoinApprovalDto, TeamDto>
{
    private readonly ITeamRepository _teams;
    private readonly ShifterDbContext _db;

    public SetJoinApprovalHandler(ITeamRepository teams, ShifterDbContext db)
    {
        _teams = teams;
        _db = db;
    }

    public async Task<TeamDto> Handle(SetJoinApprovalDto request, CancellationToken ct)
    {
        Team team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct)
            ?? throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        if (team.OwnerUserId != request.UserId)
            throw new ForbiddenException("Only the owner can change how people join.", ErrorCodes.TeamOwnerOnly);

        // Turning it off lets nobody in by itself: whoever is already waiting
        // still waits for a yes or a no, which is what they were told.
        team.JoinApproval = request.required;

        await _teams.SaveAsync(ct);

        int waiting = await _db.TeamJoinRequests.CountAsync(row => row.TeamId == team.Id, ct);

        return TeamRules.ToDto(team, request.UserId, waiting);
    }
}

public class ListJoinRequestsHandler : IRequestHandler<ListJoinRequestsDto, JoinRequestDto[]>
{
    private readonly ITeamRepository _teams;
    private readonly ShifterDbContext _db;

    public ListJoinRequestsHandler(ITeamRepository teams, ShifterDbContext db)
    {
        _teams = teams;
        _db = db;
    }

    public async Task<JoinRequestDto[]> Handle(ListJoinRequestsDto request, CancellationToken ct)
    {
        await JoinDoor.LettingAsync(_teams, request.TeamId, request.UserId, ct);

        return await JoinDoor.WaitingAsync(_db, request.TeamId, ct);
    }
}

/// <summary>A yes makes the person a member under the name they asked for; a no takes the request away. Either way they stop waiting.</summary>
public class DecideJoinRequestHandler : IRequestHandler<DecideJoinRequestDto, JoinRequestDto[]>
{
    private readonly ITeamRepository _teams;
    private readonly ShifterDbContext _db;
    private readonly IPushNotifier _push;

    public DecideJoinRequestHandler(ITeamRepository teams, ShifterDbContext db, IPushNotifier push)
    {
        _teams = teams;
        _db = db;
        _push = push;
    }

    public async Task<JoinRequestDto[]> Handle(DecideJoinRequestDto request, CancellationToken ct)
    {
        Team team = await JoinDoor.LettingAsync(_teams, request.TeamId, request.UserId, ct);

        TeamJoinRequest asked = await _db.TeamJoinRequests
            .FirstOrDefaultAsync(row => row.Id == request.RequestId && row.TeamId == team.Id, ct)
            ?? throw new NotFoundException("Nobody is waiting under that request.", ErrorCodes.TeamRequestMissing);

        bool letIn = request.Approve
            && (team.Members ?? []).All(member => member.UserId != asked.UserId);

        if (letIn)
        {
            if ((team.Members?.Count ?? 0) >= TeamRules.MaxMembers)
                throw new ConflictException("This team is full.", ErrorCodes.TeamFull);

            _db.TeamMembers.Add(new TeamMember
            {
                TeamId = team.Id,
                UserId = asked.UserId,
                DisplayName = asked.DisplayName,
                Colour = TeamRules.NextColour(team),
            });
        }

        // The membership and the end of the wait land together, so nobody is
        // ever both a member and still at the door.
        _db.TeamJoinRequests.Remove(asked);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two people answering the same request at once: the other answer
            // is the one that stands.
            throw new ConflictException("Somebody has already answered this request.", ErrorCodes.TeamRequestAnswered);
        }

        if (letIn)
        {
            await _push.NotifyAsync(
                asked.UserId,
                language => language switch
                {
                    "ru" => ("Вас впустили", $"Вы в команде «{team.Name}». Общий график уже открыт."),
                    "uk" => ("Вас впустили", $"Ви в команді «{team.Name}». Спільний графік уже відкритий."),
                    _ => ("You are in", $"You are in {team.Name}. The shared rota is open to you."),
                },
                "/schedule",
                ct);
        }

        return await JoinDoor.WaitingAsync(_db, team.Id, ct);
    }
}

/// <summary>The teams the caller is waiting to be let into.</summary>
public class ListWaitingHandler : IRequestHandler<ListWaitingDto, WaitingDto[]>
{
    private readonly ShifterDbContext _db;

    public ListWaitingHandler(ShifterDbContext db) => _db = db;

    public async Task<WaitingDto[]> Handle(ListWaitingDto request, CancellationToken ct)
        => await _db.TeamJoinRequests
            .AsNoTracking()
            .Where(row => row.UserId == request.UserId)
            // A request left from before they got in is not a wait.
            .Where(row => !row.Team!.Members!.Any(member => member.UserId == request.UserId))
            .OrderBy(row => row.RequestedAt)
            .Select(row => new WaitingDto(row.TeamId, row.Team!.Name, row.RequestedAt))
            .ToArrayAsync(ct);
}
