
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Health;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>The record's own health: what is unfilled and what it costs.</summary>
[Authorize]
[Route("shifter/v1/health/records")]
public class HealthRecordsController : ControllerBase
{
    private readonly RecordsHealthService _health;

    public HealthRecordsController(RecordsHealthService health) => _health = health;

    [HttpGet]
    public async Task<IActionResult> Read([FromServices] Shifter.Application.Common.Time.UserToday today, CancellationToken ct)
        => Ok((await _health.ReadAsync(
                User.UserId(), await today.OfAsync(User.UserId(), ct), ct))
            .Select(gap => new
            {
                kind = gap.Kind,
                count = gap.Count,
                sample = gap.Sample,
                hurts = gap.Hurts,
            }));
}
