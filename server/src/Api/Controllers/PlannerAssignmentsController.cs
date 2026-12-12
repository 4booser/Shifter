using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>Shifts the board hands out: written by a planner, answered by whoever they are for.</summary>
[Authorize]
[Route("shifter/v1/teams/{teamId:int}/planner")]
[Tags(ApiTags.Planner)]
public class PlannerAssignmentsController : ControllerBase
{
    private readonly PlannerService _planner;

    public PlannerAssignmentsController(PlannerService planner) => _planner = planner;

    [HttpPost("assignments")]
    public async Task<ActionResult<AssignmentDto>> Create(
        int teamId, [FromBody] AssignmentSaveDto request, CancellationToken ct)
        => Ok(await _planner.SaveAsync(teamId, User.UserId(), null, request, ct));

    [HttpPut("assignments/{id:int}")]
    public async Task<ActionResult<AssignmentDto>> Update(
        int teamId, int id, [FromBody] AssignmentSaveDto request, CancellationToken ct)
        => Ok(await _planner.SaveAsync(teamId, User.UserId(), id, request, ct));

    [HttpDelete("assignments/{id:int}")]
    public async Task<ActionResult> Delete(int teamId, int id, CancellationToken ct)
    {
        await _planner.DeleteAsync(teamId, User.UserId(), id, ct);

        return NoContent();
    }

    [HttpGet("mine")]
    public async Task<ActionResult<AssignmentDto[]>> Mine(int teamId, CancellationToken ct)
        => Ok(await _planner.MineAsync(teamId, User.UserId(), ct));

    [HttpPost("assignments/{id:int}/accept")]
    public async Task<ActionResult<AssignmentDto>> Accept(
        int teamId, int id, [FromBody] AcceptAssignmentDto request, CancellationToken ct)
        => Ok(await _planner.AcceptAsync(teamId, User.UserId(), id, request.template_id, ct));

    [HttpPost("assignments/{id:int}/decline")]
    public async Task<ActionResult<AssignmentDto>> Decline(int teamId, int id, CancellationToken ct)
        => Ok(await _planner.DeclineAsync(teamId, User.UserId(), id, ct));
}
