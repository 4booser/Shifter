using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>The places somebody works at, and their pay rules.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class LocationsController : ControllerBase
{
    private readonly ILocationHandler _locationHandler;

    public LocationsController(ILocationHandler locationHandler) => _locationHandler = locationHandler;

    [HttpGet]
    [Route("locations")]
    public async Task<ActionResult<LocationDto[]>> GetLocations(
        [FromQuery] bool archived,
        CancellationToken ct)
        => Ok(await _locationHandler.ListAsync(User.UserId(), archived, ct));

    [HttpPost]
    [Route("locations")]
    public async Task<ActionResult<LocationDto>> CreateLocation(
        [FromBody] LocationCreateDto request,
        CancellationToken ct)
        => Ok(await _locationHandler.CreateAsync(request, User.UserId(), ct));

    [HttpPut]
    [Route("locations/{id:int}")]
    public async Task<ActionResult<LocationDto>> UpdateLocation(
        int id,
        [FromBody] LocationCreateDto request,
        CancellationToken ct)
        => Ok(await _locationHandler.UpdateAsync(request, User.UserId(), id, ct));

    [HttpPost]
    [Route("locations/{id:int}/archived")]
    public async Task<ActionResult<LocationDto>> ArchiveLocation(
        int id,
        [FromQuery] bool value,
        CancellationToken ct)
        => Ok(await _locationHandler.SetArchivedAsync(User.UserId(), id, value, ct));

    [HttpDelete]
    [Route("locations/{id:int}")]
    public async Task<IActionResult> DeleteLocation(
        int id,
        [FromQuery] bool detach,
        CancellationToken ct)
    {
        await _locationHandler.DeleteAsync(User.UserId(), id, detach, ct);

        return NoContent();
    }
}
