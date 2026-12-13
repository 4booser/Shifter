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
    public async Task<ActionResult<PlannerWhoDto>> Who(
        int teamId, [FromQuery] DateOnly date, CancellationToken ct)
    {
        var read = await _planner.WhoAsync(teamId, User.UserId(), date, ct);

        IEnumerable<PlannerWhoRowDto> Rows(IEnumerable<Application.Features.Teams.Services.PlannerService.WhoRow> rows)
            => rows.Select(row => new PlannerWhoRowDto(row.UserId, row.Name, row.Colour, row.Detail, row.Trainee));

        return Ok(new PlannerWhoDto(Rows(read.Free), Rows(read.Busy), Rows(read.Away), Rows(read.Out)));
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
    public async Task<ActionResult<CopyWeekResultDto>> CopyWeek(
        int teamId, [FromQuery(Name = "week_start")] DateOnly weekStart, CancellationToken ct)
        => Ok(await _planner.CopyWeekAsync(teamId, User.UserId(), weekStart, ct));

    [HttpGet("availability")]
    public async Task<ActionResult<AvailabilityDto[]>> Availability(
        int teamId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
        => Ok(await _planner.AvailabilityAsync(teamId, User.UserId(), from, to, ct));

    /// <summary>Blocks a day, or lifts the block when it is already there.</summary>
    [HttpPost("availability")]
    public async Task<ActionResult<AvailabilityDto[]>> ToggleAvailability(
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

/// <summary>The day's cast: who can be asked, who already stands, who said they cannot, and who is out on a gig of their own.</summary>
public record PlannerWhoDto(
    IEnumerable<PlannerWhoRowDto> free,
    IEnumerable<PlannerWhoRowDto> busy,
    IEnumerable<PlannerWhoRowDto> away,
    IEnumerable<PlannerWhoRowDto> @out);

/// <summary>One person in the day's cast, with what puts them where they are.</summary>
public record PlannerWhoRowDto(int user_id, string name, string colour, string? detail, bool trainee);
