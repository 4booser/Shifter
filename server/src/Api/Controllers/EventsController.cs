using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>The calendar's non-working side: leave, sick days, appointments.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class EventsController : ControllerBase
{
    private readonly IEventHandler _eventHandler;

    public EventsController(IEventHandler eventHandler) => _eventHandler = eventHandler;

    /// <summary>Everything overlapping the range, so a fortnight of leave that began last month still reaches the calendar…</summary>
    [HttpGet]
    [Route("events")]
    public async Task<ActionResult<EventDto[]>> GetEvents(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
        => Ok(await _eventHandler.ListAsync(User.UserId(), from, to, ct));

    [HttpPost]
    [Route("events")]
    public async Task<ActionResult<EventDto>> CreateEvent(
        [FromBody] EventSaveDto request,
        CancellationToken ct)
        => Ok(await _eventHandler.CreateAsync(request, User.UserId(), ct));

    [HttpPut]
    [Route("events/{id:int}")]
    public async Task<ActionResult<EventDto>> UpdateEvent(
        int id,
        [FromBody] EventSaveDto request,
        CancellationToken ct)
        => Ok(await _eventHandler.UpdateAsync(request, User.UserId(), id, ct));

    [HttpDelete]
    [Route("events/{id:int}")]
    public async Task<IActionResult> DeleteEvent(int id, CancellationToken ct)
    {
        await _eventHandler.DeleteAsync(User.UserId(), id, ct);

        return NoContent();
    }
}
