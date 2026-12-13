using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services;
using Shifter.Application.Features.Business.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>Money goals and the ones already crossed.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class GoalsController : ControllerBase
{
    private readonly IGoalHandler _goals;
    private readonly GoalCheerHistory _cheers;

    public GoalsController(
        IGoalHandler goals,
        GoalCheerHistory cheers)
    {
        _goals = goals;
        _cheers = cheers;
    }

    /// <summary>The trophy shelf: every crossed goal, kept, newest first — plus the current run of closed weeks, said as a…</summary>
    [HttpGet]
    [Route("goals/history")]
    public async Task<ActionResult<GoalHistoryDto>> GoalHistory(CancellationToken ct)
        => Ok(await _cheers.OfAsync(User.UserId(), ct));

    [HttpGet]
    [Route("goals")]
    public async Task<ActionResult<GoalItemDto[]>> GetGoals(CancellationToken ct)
        => Ok(await _goals.ListAsync(User.UserId(), ct));

    /// <summary>Upsert: there is only ever one goal per period per anchor, so a client that knows what it wants should not…</summary>
    [HttpPut]
    [Route("goals")]
    public async Task<ActionResult<GoalItemDto>> SaveGoal(
        [FromBody] GoalSaveDto request,
        CancellationToken ct)
        => Ok(await _goals.SaveAsync(request, User.UserId(), ct));

    [HttpDelete]
    [Route("goals/{id:int}")]
    public async Task<IActionResult> DeleteGoal(
        int id,
        CancellationToken ct)
    {
        await _goals.DeleteAsync(User.UserId(), id, ct);

        return NoContent();
    }
}
