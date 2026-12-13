
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>Two shifts, two people, two agreements.</summary>
[Authorize]
[Route("shifter/v1/teams/{teamId:int}/swaps")]
public class SwapsController : ControllerBase
{
    private readonly SwapService _swaps;

    public SwapsController(SwapService swaps) => _swaps = swaps;

    [HttpGet]
    public async Task<ActionResult<SwapDto[]>> Mine(int teamId, CancellationToken ct)
        => Ok(await _swaps.MineAsync(User.UserId(), teamId, ct));

    [HttpPost]
    public async Task<ActionResult<SwapDto>> Propose(int teamId, [FromBody] SwapProposeDto request, CancellationToken ct)
        => Ok(await _swaps.ProposeAsync(User.UserId(), teamId, request, ct));

    [HttpPost("{id:int}/accept")]
    public async Task<ActionResult<SwapDto>> Accept(int teamId, int id, CancellationToken ct)
        => Ok(await _swaps.AcceptAsync(User.UserId(), teamId, id, ct));

    [HttpPost("{id:int}/withdraw")]
    public async Task<ActionResult<SwapDto>> Withdraw(int teamId, int id, CancellationToken ct)
        => Ok(await _swaps.WithdrawAsync(User.UserId(), teamId, id, ct));
}
