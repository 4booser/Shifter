using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>The palette for the calendar's non-working side.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class EventTemplatesController : ControllerBase
{
    private readonly IEventTemplateHandler _eventTemplateHandler;

    public EventTemplatesController(IEventTemplateHandler eventTemplateHandler) => _eventTemplateHandler = eventTemplateHandler;

    /// <summary>The palette for the calendar's non-working side.</summary>
    [HttpGet]
    [Route("event-templates")]
    public async Task<ActionResult<EventTemplateDto[]>> GetEventTemplates(
        [FromQuery] bool archived,
        CancellationToken ct)
        => Ok(await _eventTemplateHandler.ListAsync(User.UserId(), archived, ct));

    [HttpPost]
    [Route("event-templates")]
    public async Task<ActionResult<EventTemplateDto>> CreateEventTemplate(
        [FromBody] EventTemplateSaveDto request,
        CancellationToken ct)
        => Ok(await _eventTemplateHandler.CreateAsync(request, User.UserId(), ct));

    [HttpPut]
    [Route("event-templates/{id:int}")]
    public async Task<ActionResult<EventTemplateDto>> UpdateEventTemplate(
        int id,
        [FromBody] EventTemplateSaveDto request,
        CancellationToken ct)
        => Ok(await _eventTemplateHandler.UpdateAsync(request, User.UserId(), id, ct));

    [HttpPut]
    [Route("event-templates/{id:int}/archived")]
    public async Task<IActionResult> ArchiveEventTemplate(
        int id,
        [FromQuery] bool value,
        CancellationToken ct)
    {
        await _eventTemplateHandler.ArchiveAsync(User.UserId(), id, value, ct);

        return NoContent();
    }

    [HttpDelete]
    [Route("event-templates/{id:int}")]
    public async Task<IActionResult> DeleteEventTemplate(int id, CancellationToken ct)
    {
        await _eventTemplateHandler.DeleteAsync(User.UserId(), id, ct);

        return NoContent();
    }
}
