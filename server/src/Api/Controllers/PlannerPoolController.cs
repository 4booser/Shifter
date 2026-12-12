using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>The night's tip pool and how it divides.</summary>
[Authorize]
[Route("shifter/v1/teams/{teamId:int}/planner")]
[Tags(ApiTags.Planner)]
public class PlannerPoolController : ControllerBase
{
    private readonly PlannerService _planner;

    public PlannerPoolController(PlannerService planner) => _planner = planner;

    /// <summary>The night's tip pool and how it divides.</summary>
    [HttpGet("pool")]
    public async Task<ActionResult<PoolDto>> Pool(
        int teamId, [FromQuery] DateOnly date, CancellationToken ct)
        => Ok(await _planner.PoolAsync(teamId, User.UserId(), date, ct));

    /// <summary>Entering it.</summary>
    [HttpPost("pool")]
    public async Task<ActionResult<PoolDto>> SavePool(
        int teamId, [FromBody] PoolSaveDto request, CancellationToken ct)
        => Ok(await _planner.SavePoolAsync(teamId, User.UserId(), request, ct));
}
