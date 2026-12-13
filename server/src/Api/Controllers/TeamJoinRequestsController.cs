using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;

namespace Shifter.Api.Controllers;

/// <summary>The door of a team that lets people in by hand: whether it does, who waits at it, and the answer.</summary>
[Authorize]
[Route("shifter/v1/teams")]
[Tags(ApiTags.Teams)]
public class TeamJoinRequestsController : ControllerBase
{
    private readonly JoinRequestService _requests;

    public TeamJoinRequestsController(JoinRequestService requests) => _requests = requests;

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
}
