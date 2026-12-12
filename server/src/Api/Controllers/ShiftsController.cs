using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>Shift templates: the palette the calendar is painted from.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class ShiftsController : ControllerBase
{
    private readonly IShiftHandler _shiftHandler;

    public ShiftsController(IShiftHandler shiftHandler) => _shiftHandler = shiftHandler;

    [HttpGet]
    [Route("shifts")]
    public async Task<ActionResult<ShiftDto[]>> GetShifts(
        [FromQuery] bool archived,
        CancellationToken ct)
        => Ok(await _shiftHandler.ListAsync(User.UserId(), archived, ct));

    [HttpPost]
    [Route("shifts")]
    public async Task<ActionResult<ShiftDto>> CreateShift(
        [FromBody] ShiftCreateDto request,
        CancellationToken ct)
        => Ok(await _shiftHandler.CreateAsync(request, User.UserId(), ct));

    [HttpPut]
    [Route("shifts/{id:int}")]
    public async Task<ActionResult<ShiftDto>> UpdateShift(
        int id,
        [FromBody] ShiftCreateDto request,
        CancellationToken ct)
        => Ok(await _shiftHandler.UpdateAsync(request, User.UserId(), id, ct));

    /// <summary>Archiving rather than deleting: the days a template sits on keep their history, and a mistake can be undone…</summary>
    [HttpPost]
    [Route("shifts/{id:int}/archived")]
    public async Task<ActionResult<ShiftDto>> ArchiveShift(
        int id,
        [FromQuery] bool value,
        CancellationToken ct)
        => Ok(await _shiftHandler.SetArchivedAsync(User.UserId(), id, value, ct));
}
