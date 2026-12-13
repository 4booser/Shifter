using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>Time off: asked for, decided, revoked and withdrawn.</summary>
[Authorize]
[Route("shifter/v1/teams/{teamId:int}/planner")]
[Tags(ApiTags.Planner)]
public class PlannerLeaveController : ControllerBase
{
    private readonly PlannerService _planner;

    public PlannerLeaveController(PlannerService planner) => _planner = planner;

    /// <summary>A planner sees the crew's requests; everybody else sees their own.</summary>
    [HttpGet("leave")]
    public async Task<ActionResult<LeaveDto[]>> Leave(int teamId, CancellationToken ct)
        => Ok(await _planner.LeaveAsync(teamId, User.UserId(), ct));

    [HttpPost("leave")]
    public async Task<ActionResult<LeaveDto[]>> RequestLeave(
        int teamId, [FromBody] LeaveSaveDto request, CancellationToken ct)
        => Ok(await _planner.RequestLeaveAsync(teamId, User.UserId(), request, ct));

    /// <summary>Approving or declining. Never your own.</summary>
    [HttpPost("leave/{id:int}/decision")]
    public async Task<ActionResult<LeaveDto[]>> DecideLeave(
        int teamId, int id, [FromBody] LeaveDecisionDto request, CancellationToken ct)
        => Ok(await _planner.DecideLeaveAsync(teamId, User.UserId(), id, request, ct));

    /// <summary>Taking back time off already approved, with a reason. The request stays, marked revoked.</summary>
    [HttpPost("leave/{id:int}/revoke")]
    public async Task<ActionResult<LeaveDto[]>> RevokeLeave(
        int teamId, int id, [FromBody] LeaveRevokeDto request, CancellationToken ct)
        => Ok(await _planner.RevokeLeaveAsync(teamId, User.UserId(), id, request, ct));

    /// <summary>Taking your own request back — plans change, and so do holidays. Deleted while it waits, marked withdrawn once approved.</summary>
    [HttpDelete("leave/{id:int}")]
    public async Task<ActionResult<LeaveDto[]>> WithdrawLeave(
        int teamId, int id, CancellationToken ct)
        => Ok(await _planner.WithdrawLeaveAsync(teamId, User.UserId(), id, ct));
}
