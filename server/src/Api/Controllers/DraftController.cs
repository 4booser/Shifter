
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Features.Business.Services;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>Prices a hypothetical set of shifts and writes nothing.</summary>
[Authorize]
[Route("shifter/v1/days/price")]
public class DraftController : ControllerBase
{
    private readonly DraftPricer _pricer;

    public DraftController(DraftPricer pricer) => _pricer = pricer;

    public record DraftDto(int shift_id, string[] dates);

    [HttpPost]
    public async Task<ActionResult<DraftPriceDto>> Price([FromBody] DraftDto request, CancellationToken ct)
    {
        var dates = (request.dates ?? [])
            .Select(text => DateOnly.TryParse(text, out var date) ? date : (DateOnly?)null)
            .Where(date => date is not null)
            .Select(date => date!.Value)
            .Distinct()
            .ToArray();

        var priced = await _pricer.PriceAsync(User.UserId(), request.shift_id, dates, ct);

        return Ok(new DraftPriceDto(
            priced.Base,
            priced.Hours,
            priced.OvertimeExtra,
            priced.OvertimeHours,
            priced.Total));
    }
}

/// <summary>What a hypothetical set of shifts would pay.</summary>
public record DraftPriceDto(
    decimal base_pay,
    double hours,
    /// <summary>The premium the draft adds, given the real week around it.</summary>
    decimal overtime_extra,
    double overtime_hours,
    decimal total);
