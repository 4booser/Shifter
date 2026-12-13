using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>The sales positions a shift can carry a share of.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class SalesController : ControllerBase
{
    private readonly ISalesHandler _salesHandler;

    public SalesController(ISalesHandler salesHandler) => _salesHandler = salesHandler;

    [HttpDelete]
    [Route("sales/{id:int}")]
    public async Task<IActionResult> DeleteSales(int id, CancellationToken ct)
    {
        await _salesHandler.DeleteAsync(User.UserId(), id, ct);

        return NoContent();
    }

    [HttpGet]
    [Route("sales")]
    public async Task<ActionResult<SalesDto[]>> GetSales(
        [FromQuery] bool archived,
        CancellationToken ct)
        => Ok(await _salesHandler.ListAsync(User.UserId(), archived, ct));

    [HttpPost]
    [Route("sales")]
    public async Task<ActionResult<SalesDto>> CreateSales(
        [FromBody] SalesCreateDto request,
        CancellationToken ct)
        => Ok(await _salesHandler.CreateAsync(request, User.UserId(), ct));

    [HttpPut]
    [Route("sales/{id:int}")]
    public async Task<ActionResult<SalesDto>> UpdateSales(
        int id,
        [FromBody] SalesCreateDto request,
        CancellationToken ct)
        => Ok(await _salesHandler.UpdateAsync(request, User.UserId(), id, ct));

    [HttpPost]
    [Route("sales/{id:int}/archived")]
    public async Task<ActionResult<SalesDto>> ArchiveSales(
        int id,
        [FromQuery] bool value,
        CancellationToken ct)
        => Ok(await _salesHandler.SetArchivedAsync(User.UserId(), id, value, ct));
}
