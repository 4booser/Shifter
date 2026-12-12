using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Features.Rosters;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>A roster's months: read, written a batch of cells at a time, repeated, filled and cleared.</summary>
[Authorize]
[Route("shifter/v1/rosters")]
[Tags(ApiTags.Roster)]
public class RosterMonthController : ControllerBase
{
    private readonly RosterService _rosters;

    public RosterMonthController(RosterService rosters) => _rosters = rosters;

    // Compat (README, «Версия приложения и ветки совместимости»): the default without bare=1 goes once ClientPolicy
    // MinSupported on both phones is a build that sends bare=1, as every build since the store release does.
    /// <summary>Days with no set time only with bare=1: a build from before them reads a null time and falls over.</summary>
    [HttpGet("{id:int}/month/{month}")]
    public async Task<ActionResult<RosterMonthDto>> Month(
        int id, string month, [FromQuery(Name = "bare")] string? bare, CancellationToken ct)
        => Ok(await _rosters.MonthAsync(id, User.UserId(), month, bare == "1", ct));

    /// <summary>A batch of cells, all of it or none.</summary>
    [HttpPut("{id:int}/cells")]
    public async Task<ActionResult> Cells(int id, [FromBody] RosterCellsDto? request, CancellationToken ct)
    {
        await _rosters.SaveCellsAsync(id, User.UserId(), request, ct);

        return NoContent();
    }

    /// <summary>Fills a month from the one before it.</summary>
    [HttpPost("{id:int}/repeat")]
    public async Task<ActionResult<RosterRepeatedDto>> Repeat(
        int id, [FromBody] RosterRepeatDto? request, CancellationToken ct)
        => Ok(await _rosters.RepeatAsync(id, User.UserId(), request, ct));

    /// <summary>Puts everybody on their usual days, from the owner's today in the month being lived through.</summary>
    [HttpPost("{id:int}/fill")]
    public async Task<ActionResult<RosterFilledDto>> Fill(
        int id, [FromBody] RosterFillDto? request, CancellationToken ct)
        => Ok(await _rosters.FillAsync(id, User.UserId(), request, ct));

    /// <summary>Empties a month from the owner's today on, so a fill can start over.</summary>
    [HttpPost("{id:int}/clear")]
    public async Task<ActionResult<RosterClearedDto>> Clear(
        int id, [FromBody] RosterFillDto? request, CancellationToken ct)
        => Ok(await _rosters.ClearAsync(id, User.UserId(), request, ct));
}
