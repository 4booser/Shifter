using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

// The board is served by a controller per part of it, all under the one route and the Planner tag the clients'
// types are generated under: the week here, assignments, the tip pool, the handover and leave apart.
/// <summary>The manager's board over HTTP: the week, who can be asked, filling and publishing it.</summary>
[Authorize]
[Route("shifter/v1/teams/{teamId:int}/planner")]
[Tags(ApiTags.Planner)]
public class PlannerController : ControllerBase
{
    private readonly PlannerService _planner;

    public PlannerController(PlannerService planner) => _planner = planner;

    [HttpGet]
    public async Task<ActionResult<PlannerBoardDto>> Board(
        int teamId,
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
        => Ok(await _planner.BoardAsync(teamId, User.UserId(), from, to, ct));

    /// <summary>The day's cast: who can be asked, who stands, who said no.</summary>
    [HttpGet("who")]
    public async Task<IActionResult> Who(
        int teamId, [FromQuery] DateOnly date, CancellationToken ct)
    {
        var read = await _planner.WhoAsync(teamId, User.UserId(), date, ct);

        object Rows(IEnumerable<Application.Features.Teams.Services.PlannerService.WhoRow> rows)
            => rows.Select(row => new
            {
                user_id = row.UserId,
                name = row.Name,
                colour = row.Colour,
                detail = row.Detail,
                trainee = row.Trainee,
            });

        return Ok(new { free = Rows(read.Free), busy = Rows(read.Busy), away = Rows(read.Away), @out = Rows(read.Out) });
    }

    [HttpPost("publish")]
    public async Task<ActionResult<PublishResultDto>> Publish(
        int teamId,
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
        => Ok(await _planner.PublishAsync(teamId, User.UserId(), from, to, ct));

    /// <summary>Hands one slot out to whoever can take it.</summary>
    [HttpPost("fill")]
    public async Task<ActionResult<FillResultDto>> Fill(
        int teamId, [FromBody] FillSlotDto request, CancellationToken ct)
        => Ok(await _planner.FillAsync(teamId, User.UserId(), request, ct));

    [HttpPost("copy-week")]
    public async Task<IActionResult> CopyWeek(
        int teamId, [FromQuery(Name = "week_start")] DateOnly weekStart, CancellationToken ct)
        => Ok(await _planner.CopyWeekAsync(teamId, User.UserId(), weekStart, ct));

    [HttpGet("availability")]
    public async Task<IActionResult> Availability(
        int teamId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
        => Ok(await _planner.AvailabilityAsync(teamId, User.UserId(), from, to, ct));

    /// <summary>Blocks a day, or lifts the block when it is already there.</summary>
    [HttpPost("availability")]
    public async Task<IActionResult> ToggleAvailability(
        int teamId, [FromBody] AvailabilitySaveDto request, CancellationToken ct)
        => Ok(await _planner.ToggleAvailabilityAsync(teamId, User.UserId(), request, ct));

    [HttpPut("members/{memberUserId:int}/manager")]
    public async Task<ActionResult> SetManager(
        int teamId, int memberUserId, [FromBody] SetManagerBody request, CancellationToken ct)
    {
        await _planner.SetManagerAsync(teamId, User.UserId(), memberUserId, request.is_manager, ct);

        return NoContent();
    }

    public record SetManagerBody(bool is_manager);
}
