using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>What the shift going home leaves for the shift coming in.</summary>
[Authorize]
[Route("shifter/v1/teams/{teamId:int}/planner")]
[Tags(ApiTags.Planner)]
public class PlannerHandoverController : ControllerBase
{
    private readonly PlannerService _planner;

    public PlannerHandoverController(PlannerService planner) => _planner = planner;

    /// <summary>What the shift going home knows and the shift coming in does not: one note for the day, and everything the…</summary>
    [HttpGet("handover")]
    public async Task<ActionResult<HandoverReadDto>> Handover(
        int teamId, [FromQuery] DateOnly date, CancellationToken ct)
    {
        var (note, stops) = await _planner.HandoverAsync(teamId, User.UserId(), date, ct);

        return Ok(new HandoverReadDto(note, stops));
    }

    /// <summary>Anybody in the crew may write it.</summary>
    [HttpPost("handover")]
    public async Task<ActionResult<HandoverDto>> WriteHandover(
        int teamId, [FromBody] HandoverSaveDto request, CancellationToken ct)
        => Ok(await _planner.WriteHandoverAsync(teamId, User.UserId(), request, ct));

    [HttpPost("handover/stops")]
    public async Task<ActionResult<StopItemDto[]>> RaiseStop(
        int teamId, [FromBody] StopItemSaveDto request, CancellationToken ct)
        => Ok(await _planner.RaiseStopAsync(teamId, User.UserId(), request, ct));

    /// <summary>It came back, or it was fixed.</summary>
    [HttpDelete("handover/stops/{id:int}")]
    public async Task<ActionResult<StopItemDto[]>> ClearStop(
        int teamId, int id, CancellationToken ct)
        => Ok(await _planner.ClearStopAsync(teamId, User.UserId(), id, ct));
}

/// <summary>The day's handover note and everything the room is currently missing.</summary>
public record HandoverReadDto(HandoverDto note, StopItemDto[] stops);
