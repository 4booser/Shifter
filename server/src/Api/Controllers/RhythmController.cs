
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Rhythm;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>The rota's rhythm: sleep windows and what long runs cost.</summary>
[Authorize]
[Route("shifter/v1/rhythm")]
public class RhythmController : ControllerBase
{
    private readonly RhythmService _rhythm;

    public RhythmController(RhythmService rhythm) => _rhythm = rhythm;

    [HttpGet("rest")]
    public async Task<ActionResult<RestWindowsDto>> Rest(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        var read = await _rhythm.RestAsync(User.UserId(), from, to, ct);

        return Ok(new RestWindowsDto(
            read.Threshold,
            read.Windows.Select(window => new RestWindowDto(
                window.Ended,
                window.Resumed,
                window.Hours,
                window.Short)),
            read.ShortCount,
            read.Shortest));
    }

    /// <summary>Null-shaped honesty: too little data answers 204, not zeros.</summary>
    [HttpGet("fatigue")]
    public async Task<ActionResult<FatigueDto>> Fatigue([FromServices] Shifter.Application.Common.Time.UserToday today, CancellationToken ct)
    {
        var verdict = await _rhythm.FatigueAsync(
            User.UserId(), await today.OfAsync(User.UserId(), ct), ct);

        if (verdict is null) return NoContent();

        return Ok(new FatigueDto(
            verdict.FreshDays,
            verdict.DeepDays,
            verdict.FreshPerHour,
            verdict.DeepPerHour,
            verdict.Percent,
            verdict.IsNoticeable));
    }
}

/// <summary>The rests between one worked span and the next, and how many fell short of the threshold.</summary>
public record RestWindowsDto(
    double threshold,
    IEnumerable<RestWindowDto> windows,
    int short_count,
    double? shortest);

/// <summary>One rest: when the work ended, when it resumed, and whether that was too short.</summary>
public record RestWindowDto(string ended, string resumed, double hours, bool @short);

/// <summary>What long runs of work cost: tips per hour on the first days of a run against the days deep into one.</summary>
public record FatigueDto(
    int fresh_days,
    int deep_days,
    decimal fresh_per_hour,
    decimal deep_per_hour,
    /// <summary>Signed: −18 means deep days ran eighteen per cent lower.</summary>
    int percent,
    /// <summary>False where the two sides differ by too little to mention.</summary>
    bool noticeable);
