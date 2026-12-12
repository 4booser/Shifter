using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Features.Rosters;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>Who a roster is written for: its positions and the people on it.</summary>
[Authorize]
[Route("shifter/v1/rosters")]
[Tags(ApiTags.Roster)]
public class RosterStaffController : ControllerBase
{
    private readonly RosterService _rosters;

    public RosterStaffController(RosterService rosters) => _rosters = rosters;

    [HttpPost("{id:int}/positions")]
    public async Task<ActionResult<RosterPositionDto>> AddPosition(
        int id, [FromBody] RosterPositionSaveDto? request, CancellationToken ct)
        => Ok(await _rosters.AddPositionAsync(id, User.UserId(), request, ct));

    [HttpPut("{id:int}/positions/{positionId:int}")]
    public async Task<ActionResult<RosterPositionSavedDto>> UpdatePosition(
        int id, int positionId, [FromBody] RosterPositionSaveDto? request, CancellationToken ct)
        => Ok(await _rosters.UpdatePositionAsync(id, User.UserId(), positionId, request, ct));

    /// <summary>The people on it stay, with no position.</summary>
    [HttpDelete("{id:int}/positions/{positionId:int}")]
    public async Task<ActionResult<RosterRestampedDto>> DeletePosition(int id, int positionId, CancellationToken ct)
        => Ok(await _rosters.DeletePositionAsync(id, User.UserId(), positionId, ct));

    [HttpPost("{id:int}/people")]
    public async Task<ActionResult<RosterPersonDto>> AddPerson(
        int id, [FromBody] RosterPersonSaveDto? request, CancellationToken ct)
        => Ok(await _rosters.AddPersonAsync(id, User.UserId(), request, ct));

    [HttpPut("{id:int}/people/{personId:int}")]
    public async Task<ActionResult<RosterPersonSavedDto>> UpdatePerson(
        int id, int personId, [FromBody] RosterPersonSaveDto? request, CancellationToken ct)
        => Ok(await _rosters.UpdatePersonAsync(id, User.UserId(), personId, request, ct));

    [HttpDelete("{id:int}/people/{personId:int}")]
    public async Task<ActionResult> DeletePerson(int id, int personId, CancellationToken ct)
    {
        await _rosters.DeletePersonAsync(id, User.UserId(), personId, ct);

        return NoContent();
    }
}
