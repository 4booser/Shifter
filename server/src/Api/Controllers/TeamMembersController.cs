using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;

namespace Shifter.Api.Controllers;

/// <summary>Who is in a team, how you appear in it, and leaving it or being taken out.</summary>
[Authorize]
[Route("shifter/v1/teams")]
[Tags(ApiTags.Teams)]
public class TeamMembersController : ControllerBase
{
    private readonly TeamService _teams;
    private readonly TeamAdminService _admin;

    public TeamMembersController(TeamService teams, TeamAdminService admin)
    {
        _teams = teams;
        _admin = admin;
    }

    /// <summary>Everybody in the team, and whom the caller may take out of it.</summary>
    [HttpGet]
    [Route("{id:int}/members")]
    public async Task<ActionResult<TeamMemberDto[]>> Members(int id, CancellationToken ct)
        => Ok(await _admin.MembersAsync(new ListMembersDto(User.UserId(), id), ct));

    /// <summary>Takes somebody out of the team, and issues a new code.</summary>
    [HttpDelete]
    [Route("{id:int}/members/{memberUserId:int}")]
    public async Task<ActionResult<TeamMemberDto[]>> Remove(int id, int memberUserId, CancellationToken ct)
        => Ok(await _admin.RemoveAsync(new RemoveMemberDto(User.UserId(), id, memberUserId), ct));

    /// <summary>Leaves the team. An owner leaving hands it on to a manager or the longest-standing member, and takes it along only when nobody else is in it.</summary>
    [HttpDelete]
    [Route("{id:int}/me")]
    public async Task<IActionResult> Leave(int id, CancellationToken ct)
    {
        await _teams.LeaveAsync(new LeaveTeamDto(User.UserId(), id), ct);

        return NoContent();
    }

    /// <summary>How you appear to this crew and what you let them see.</summary>
    [HttpPatch]
    [Route("{id:int}/me")]
    public async Task<ActionResult<MembershipDto>> UpdateMembership(
        int id,
        [FromBody] MembershipBody request,
        CancellationToken ct)
        => Ok(await _teams.UpdateMembershipAsync(
            new UpdateMembershipDto(
                User.UserId(),
                id,
                request.display_name,
                request.colour,
                request.share_earnings,
                request.private_by_default,
                request.trainee,
                request.trial_ends_on,
                request.share_gigs),
            ct));

    /// <summary>Which of your own places this team is; null lets it go.</summary>
    [HttpPut]
    [Route("{id:int}/me/location")]
    public async Task<ActionResult<MembershipDto>> SetPlace(int id, [FromBody] PlaceBody request, CancellationToken ct)
        => Ok(await _admin.SetPlaceAsync(new SetPlaceDto(User.UserId(), id, request.location_id), ct));
}
