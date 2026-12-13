using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;

namespace Shifter.Api.Controllers;

// A team is served by a controller per part of it, all under the one route and the Teams tag the clients' types
// are generated under: the team itself here, its door, its members and the rota apart.
/// <summary>Teams: the ones you are in, starting one, joining by code, and what only the owner does.</summary>
[Authorize]
[Route("shifter/v1/teams")]
[Tags(ApiTags.Teams)]
public class TeamsController : Controller
{
    private readonly TeamService _teams;
    private readonly TeamAdminService _admin;

    public TeamsController(TeamService teams, TeamAdminService admin)
    {
        _teams = teams;
        _admin = admin;
    }

    [HttpGet]
    public async Task<ActionResult<TeamDto[]>> List(CancellationToken ct)
        => Ok(await _teams.ListAsync(new ListTeamsDto(User.UserId()), ct));

    [HttpPost]
    public async Task<ActionResult<TeamDto>> Create(
        [FromBody] CreateTeamBody request,
        CancellationToken ct)
        => Ok(await _teams.CreateAsync(new CreateTeamDto(User.UserId(), request.name), ct));

    /// <summary>Joining by code: 200 and the team, or 202 where the team lets people in by hand and the caller is now waiting.</summary>
    [HttpPost]
    [Route("join")]
    [EnableRateLimiting(HardeningExtensions.JoinPolicy)]
    public async Task<ActionResult<TeamDto>> Join(
        [FromBody] JoinTeamBody request,
        CancellationToken ct)
    {
        TeamDto team = await _teams.JoinAsync(
            new JoinTeamDto(User.UserId(), request.invite_code, request.display_name), ct);

        return team.pending ? Accepted(team) : Ok(team);
    }

    /// <summary>Renames the team. The owner's alone.</summary>
    [HttpPut]
    [Route("{id:int}")]
    public async Task<ActionResult<TeamDto>> Rename(int id, [FromBody] RenameTeamBody request, CancellationToken ct)
        => Ok(await _admin.RenameAsync(new RenameTeamDto(User.UserId(), id, request.name), ct));

    /// <summary>Ends the team for everybody in it. The owner's alone.</summary>
    [HttpDelete]
    [Route("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await _admin.DeleteAsync(new DeleteTeamDto(User.UserId(), id), ct);

        return NoContent();
    }

    /// <summary>Hands the team to somebody in it.</summary>
    [HttpPost]
    [Route("{id:int}/owner")]
    public async Task<ActionResult<TeamDto>> HandOver(int id, [FromBody] OwnerBody request, CancellationToken ct)
        => Ok(await _admin.HandOverAsync(new TransferOwnershipDto(User.UserId(), id, request.user_id), ct));

    /// <summary>Issues a new invite code; the old one stops working at once.</summary>
    [HttpPost]
    [Route("{id:int}/code")]
    public async Task<ActionResult<TeamDto>> RotateCode(int id, CancellationToken ct)
        => Ok(await _teams.RotateCodeAsync(new RotateCodeDto(User.UserId(), id), ct));
}
