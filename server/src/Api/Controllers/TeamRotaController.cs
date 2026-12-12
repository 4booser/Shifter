using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;

namespace Shifter.Api.Controllers;

/// <summary>The shared rota: who is on and for how long, which of your shifts it shows, and covering one another's.</summary>
[Authorize]
[Route("shifter/v1/teams")]
[Tags(ApiTags.Teams)]
public class TeamRotaController : ControllerBase
{
    private readonly RotaService _rota;
    private readonly TeamService _teams;
    private readonly CoverService _cover;

    public TeamRotaController(RotaService rota, TeamService teams, CoverService cover)
    {
        _rota = rota;
        _teams = teams;
        _cover = cover;
    }

    [HttpGet]
    [Route("{id:int}/rota")]
    public async Task<ActionResult<RotaDto>> Rota(
        int id,
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
        => Ok(await _rota.GetAsync(new GetRotaDto(User.UserId(), id, from, to), ct));

    /// <summary>Whether one shift of yours shows on the rota.</summary>
    [HttpPut]
    [Route("shifts/{dayShiftId:int}/visibility")]
    public async Task<IActionResult> SetVisibility(
        int dayShiftId,
        [FromBody] VisibilityBody request,
        CancellationToken ct)
    {
        await _teams.SetShiftVisibilityAsync(new SetShiftVisibilityDto(User.UserId(), dayShiftId, request.visible), ct);

        return NoContent();
    }

    /// <summary>Offering to take a shift somebody has asked to have covered.</summary>
    [HttpPost]
    [Route("{id:int}/cover/{dayShiftId:int}")]
    public async Task<ActionResult<RotaOfferDto>> OfferCover(
        int id,
        int dayShiftId,
        CancellationToken ct)
        => Ok(await _cover.OfferAsync(new OfferCoverDto(User.UserId(), id, dayShiftId), ct));

    [HttpDelete]
    [Route("{id:int}/cover/offers/{offerId:int}")]
    public async Task<IActionResult> WithdrawCover(int id, int offerId, CancellationToken ct)
    {
        await _cover.WithdrawAsync(new WithdrawCoverDto(User.UserId(), id, offerId), ct);

        return NoContent();
    }

    /// <summary>Handing the shift over.</summary>
    [HttpPost]
    [Route("{id:int}/cover/offers/{offerId:int}/accept")]
    public async Task<ActionResult<AcceptedCoverDto>> AcceptCover(
        int id,
        int offerId,
        CancellationToken ct)
        => Ok(await _cover.AcceptAsync(new AcceptCoverDto(User.UserId(), id, offerId), ct));
}
