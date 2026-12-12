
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
    public async Task<IActionResult> Rest(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct)
    {
        var read = await _rhythm.RestAsync(User.UserId(), from, to, ct);

        return Ok(new
        {
            threshold = read.Threshold,
            windows = read.Windows.Select(window => new
            {
                ended = window.Ended,
                resumed = window.Resumed,
                hours = window.Hours,
                @short = window.Short,
            }),
            short_count = read.ShortCount,
            shortest = read.Shortest,
        });
    }

    /// <summary>Null-shaped honesty: too little data answers 204, not zeros.</summary>
    [HttpGet("fatigue")]
    public async Task<IActionResult> Fatigue([FromServices] Shifter.Application.Common.Time.UserToday today, CancellationToken ct)
    {
        var verdict = await _rhythm.FatigueAsync(
            User.UserId(), await today.OfAsync(User.UserId(), ct), ct);

        if (verdict is null) return NoContent();

        return Ok(new
        {
            fresh_days = verdict.FreshDays,
            deep_days = verdict.DeepDays,
            fresh_per_hour = verdict.FreshPerHour,
            deep_per_hour = verdict.DeepPerHour,
            percent = verdict.Percent,
            noticeable = verdict.IsNoticeable,
        });
    }
}
