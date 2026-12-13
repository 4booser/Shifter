using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Domain.Entities;

namespace Shifter.Api.Controllers;

/// <summary>A job advert read into the beginnings of a shift template.</summary>
[Authorize]
[Route("shifter/v1/advert")]
public class AdvertController : ControllerBase
{
    [HttpPost("read")]
    public ActionResult<AdvertReadDto> ReadAdvert([FromBody] AdvertDto request)
    {
        var read = JobAdvert.Parse(request.text);

        return Ok(new AdvertReadDto(
            read.PayAmount,
            read.PayPeriod,
            read.Percent,
            read.Start?.ToString("HH:mm"),
            read.End?.ToString("HH:mm"),
            read.BreakMinutes));
    }
}

public record AdvertDto(string? text);

/// <summary>What an advert said about the pay and the hours.</summary>
/// <remarks>
/// Null all the way down for anything the advert did not say. A blank field in
/// the form is a question; a filled one is an answer, and only one of those can
/// be wrong about somebody's pay.
/// </remarks>
public record AdvertReadDto(
    decimal? pay_amount,
    string? pay_period,
    decimal? percent,
    /// <summary>"HH:mm".</summary>
    string? start,
    /// <summary>"HH:mm".</summary>
    string? end,
    int? break_minutes);
