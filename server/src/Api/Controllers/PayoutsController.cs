using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Repositories;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>Money that arrived, when more was due, and the line drawn under a shortfall.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class PayoutsController : ControllerBase
{
    private readonly IPayoutHandler _payoutHandler;
    private readonly IReconciliationHandler _reconciliation;
    private readonly IShifterCommand _command;

    public PayoutsController(
        IPayoutHandler payoutHandler,
        IReconciliationHandler reconciliation,
        IShifterCommand command)
    {
        _payoutHandler = payoutHandler;
        _reconciliation = reconciliation;
        _command = command;
    }

    /// <summary>When money is due, from whom, and whether it arrived in full.</summary>
    [HttpGet]
    [Route("payouts/schedule")]
    public async Task<ActionResult<ReconciliationDto>> PayoutSchedule(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
        => Ok(await _reconciliation.BuildAsync(User.UserId(), from, to, ct));

    /// <summary>Draws a line under one shortfall, or lifts the line again.</summary>
    [HttpGet]
    [Route("payouts/check")]
    public async Task<ActionResult<PayslipCheckDto>> PayslipCheck(
        [FromQuery] int location_id,
        [FromQuery] DateOnly on,
        [FromQuery] string? stream,
        CancellationToken ct)
        => Ok(await _reconciliation.CheckAsync(User.UserId(), location_id, on, ct, stream));

    [HttpPost]
    [Route("payouts/settle")]
    public async Task<ActionResult> SettlePeriod(
        [FromBody] SettlePeriodDto request,
        CancellationToken ct)
    {
        if (request.kind is not (null or "paid" or "written-off"))
            throw new ValidationException("A shortfall is either paid off the books or written off.", ErrorCodes.FieldChoice);

        if (request.stream is not ("all" or "wage" or "commission"))
            throw new ValidationException("There is no such payment.", ErrorCodes.FieldChoice);

        if (request.note?.Length > Shifter.Domain.Entities.PeriodSettlement.NoteMax)
            throw new ValidationException("The note is too long.", ErrorCodes.FieldTooLong);

        await _command.SettlePeriodAsync(
            User.UserId(),
            request.location_id,
            request.period_from,
            request.stream,
            request.kind,
            string.IsNullOrWhiteSpace(request.note) ? null : request.note.Trim(),
            ct);

        return NoContent();
    }

    [HttpGet]
    [Route("payouts")]
    public async Task<ActionResult<PayoutDto[]>> GetPayouts(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
        => Ok(await _payoutHandler.ListAsync(User.UserId(), from, to, ct));

    [HttpPost]
    [Route("payouts")]
    public async Task<ActionResult<PayoutDto>> CreatePayout(
        [FromBody] PayoutCreateDto request,
        CancellationToken ct)
        => Ok(await _payoutHandler.CreateAsync(request, User.UserId(), ct));

    [HttpPut]
    [Route("payouts/{id:int}")]
    public async Task<ActionResult<PayoutDto>> UpdatePayout(
        int id,
        [FromBody] PayoutCreateDto request,
        CancellationToken ct)
        => Ok(await _payoutHandler.UpdateAsync(request, User.UserId(), id, ct));

    /// <summary>The clean slate: every payment and every period verdict, gone.</summary>
    [HttpDelete]
    [Route("payouts")]
    public async Task<ActionResult<PayoutsWipedDto>> WipePayouts(CancellationToken ct)
        => Ok(new PayoutsWipedDto(await _payoutHandler.WipeAsync(User.UserId(), ct)));

    [HttpDelete]
    [Route("payouts/{id:int}")]
    public async Task<IActionResult> DeletePayout(int id, CancellationToken ct)
    {
        await _payoutHandler.DeleteAsync(User.UserId(), id, ct);

        return NoContent();
    }
}

/// <summary>Drawing a line under one shortfall.</summary>
public record SettlePeriodDto(
    int location_id,
    DateOnly period_from,
    string stream,
    /// <summary>"paid", "written-off", or null to reopen it.</summary>
    string? kind,
    string? note);

/// <summary>How many payments the clean slate took away.</summary>
public record PayoutsWipedDto(int deleted);
