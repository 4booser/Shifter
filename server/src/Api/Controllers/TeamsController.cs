using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;

namespace Shifter.Api.Controllers;

/// <summary>The shared rota: who is on and for how long.</summary>
[Authorize]
[Route("shifter/v1/teams")]
public class TeamsController : Controller
{
    private readonly TeamService _teams;
    private readonly TeamAdminService _admin;
    private readonly JoinRequestService _requests;
    private readonly RotaService _rota;
    private readonly CoverService _cover;

    public TeamsController(
        TeamService teams,
        TeamAdminService admin,
        JoinRequestService requests,
        RotaService rota,
        CoverService cover)
    {
        _teams = teams;
        _admin = admin;
        _requests = requests;
        _rota = rota;
        _cover = cover;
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

    /// <summary>The teams you have asked to join and are waiting on. Taken back the way a team is left.</summary>
    [HttpGet]
    [Route("waiting")]
    public async Task<ActionResult<WaitingDto[]>> Waiting(CancellationToken ct)
        => Ok(await _requests.WaitingAsync(new ListWaitingDto(User.UserId()), ct));

    /// <summary>Whether people with the code wait to be let in.</summary>
    [HttpPut]
    [Route("{id:int}/approval")]
    public async Task<ActionResult<TeamDto>> SetJoinApproval(
        int id,
        [FromBody] JoinApprovalBody request,
        CancellationToken ct)
        => Ok(await _requests.SetApprovalAsync(new SetJoinApprovalDto(User.UserId(), id, request.required), ct));

    /// <summary>Who is waiting to be let in, for the owner and the managers.</summary>
    [HttpGet]
    [Route("{id:int}/requests")]
    public async Task<ActionResult<JoinRequestDto[]>> JoinRequests(int id, CancellationToken ct)
        => Ok(await _requests.ListAsync(new ListJoinRequestsDto(User.UserId(), id), ct));

    [HttpPost]
    [Route("{id:int}/requests/{requestId:int}/approve")]
    public async Task<ActionResult<JoinRequestDto[]>> ApproveJoin(int id, int requestId, CancellationToken ct)
        => Ok(await _requests.DecideAsync(new DecideJoinRequestDto(User.UserId(), id, requestId, true), ct));

    [HttpDelete]
    [Route("{id:int}/requests/{requestId:int}")]
    public async Task<ActionResult<JoinRequestDto[]>> DeclineJoin(int id, int requestId, CancellationToken ct)
        => Ok(await _requests.DecideAsync(new DecideJoinRequestDto(User.UserId(), id, requestId, false), ct));

    /// <summary>Leaves the team. An owner leaving hands it on to a manager or the longest-standing member, and takes it along only when nobody else is in it.</summary>
    [HttpDelete]
    [Route("{id:int}/me")]
    public async Task<IActionResult> Leave(int id, CancellationToken ct)
    {
        await _teams.LeaveAsync(new LeaveTeamDto(User.UserId(), id), ct);

        return NoContent();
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

    /// <summary>Which of your own places this team is; null lets it go.</summary>
    [HttpPut]
    [Route("{id:int}/me/location")]
    public async Task<ActionResult<MembershipDto>> SetPlace(int id, [FromBody] PlaceBody request, CancellationToken ct)
        => Ok(await _admin.SetPlaceAsync(new SetPlaceDto(User.UserId(), id, request.location_id), ct));

    /// <summary>Issues a new invite code; the old one stops working at once.</summary>
    [HttpPost]
    [Route("{id:int}/code")]
    public async Task<ActionResult<TeamDto>> RotateCode(int id, CancellationToken ct)
        => Ok(await _teams.RotateCodeAsync(new RotateCodeDto(User.UserId(), id), ct));

    [HttpGet]
    [Route("{id:int}/rota")]
    public async Task<ActionResult<RotaDto>> Rota(
        int id,
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
        => Ok(await _rota.GetAsync(new GetRotaDto(User.UserId(), id, from, to), ct));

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

    /// <summary>Whether one shift of yours shows on the rota.</summary>
    [HttpPut]
    [Route("shifts/{dayShiftId:int}/visibility")]
    public async Task<IActionResult> SetVisibility(
        int dayShiftId,
        [FromBody] VisibilityBody request,
        CancellationToken ct)
    {
        await _teams.SetShiftVisibilityAsync(new SetShiftVisibilityDto(User.UserId(), dayShiftId, request.visible), ct);

        return NoContent();
    }

    /// <summary>Offering to take a shift somebody has asked to have covered.</summary>
    [HttpPost]
    [Route("{id:int}/cover/{dayShiftId:int}")]
    public async Task<ActionResult<RotaOfferDto>> OfferCover(
        int id,
        int dayShiftId,
        CancellationToken ct)
        => Ok(await _cover.OfferAsync(new OfferCoverDto(User.UserId(), id, dayShiftId), ct));

    [HttpDelete]
    [Route("{id:int}/cover/offers/{offerId:int}")]
    public async Task<IActionResult> WithdrawCover(int id, int offerId, CancellationToken ct)
    {
        await _cover.WithdrawAsync(new WithdrawCoverDto(User.UserId(), id, offerId), ct);

        return NoContent();
    }

    /// <summary>Handing the shift over.</summary>
    [HttpPost]
    [Route("{id:int}/cover/offers/{offerId:int}/accept")]
    public async Task<ActionResult<AcceptedCoverDto>> AcceptCover(
        int id,
        int offerId,
        CancellationToken ct)
        => Ok(await _cover.AcceptAsync(new AcceptCoverDto(User.UserId(), id, offerId), ct));
}
