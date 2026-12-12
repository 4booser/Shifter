using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Features.Rosters;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

// A roster is served by a controller per part of it, all under the one route and the Roster tag the clients' types
// are generated under: the roster itself here, its months, and its positions and people apart.
/// <summary>A roster over HTTP, for the one person who writes it: the rosters themselves, their venue hours and their link.</summary>
[Authorize]
[Route("shifter/v1/rosters")]
[Tags(ApiTags.Roster)]
public class RosterController : ControllerBase
{
    private readonly RosterService _rosters;

    public RosterController(RosterService rosters) => _rosters = rosters;

    [HttpGet]
    public async Task<ActionResult<RosterDto[]>> List(CancellationToken ct)
        => Ok(await _rosters.ListAsync(User.UserId(), ct));

    [HttpPost]
    public async Task<ActionResult<RosterDto>> Create([FromBody] RosterSaveDto? request, CancellationToken ct)
        => Ok(await _rosters.CreateAsync(User.UserId(), request, ct));

    [HttpPut("{id:int}")]
    public async Task<ActionResult<RosterDto>> Rename(int id, [FromBody] RosterSaveDto? request, CancellationToken ct)
        => Ok(await _rosters.RenameAsync(id, User.UserId(), request, ct));

    [HttpDelete("{id:int}")]
    public async Task<ActionResult> Delete(int id, CancellationToken ct)
    {
        await _rosters.DeleteAsync(id, User.UserId(), ct);

        return NoContent();
    }

    /// <summary>The venue's open weekdays, the whole list at once.</summary>
    [HttpPut("{id:int}/venue-hours")]
    public async Task<ActionResult<RosterVenueSavedDto>> VenueHours(
        int id, [FromBody] RosterVenueSaveDto? request, CancellationToken ct)
        => Ok(await _rosters.SaveVenueHoursAsync(id, User.UserId(), request, ct));

    /// <summary>Turns the link on, or replaces it, which kills the old one at once.</summary>
    [HttpPost("{id:int}/share")]
    public async Task<ActionResult<RosterShareDto>> Share(int id, CancellationToken ct)
        => Ok(await _rosters.ShareAsync(id, User.UserId(), ct));

    [HttpDelete("{id:int}/share")]
    public async Task<ActionResult> Unshare(int id, CancellationToken ct)
    {
        await _rosters.UnshareAsync(id, User.UserId(), ct);

        return NoContent();
    }
}
