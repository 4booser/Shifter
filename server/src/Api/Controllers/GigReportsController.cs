using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;

using Shifter.Application.Features.Gigs;

namespace Shifter.Api.Controllers;

/// <summary>Complaints about what is on the board, and blocks between two people on it.</summary>
[Authorize]
[Route("shifter/v1/gigs")]
[Tags(ApiTags.Gigs)]
public class GigReportsController : ControllerBase
{
    private readonly GigModeration _moderation;

    public GigReportsController(GigModeration moderation) => _moderation = moderation;

    /// <summary>A complaint about a listing, a card or a review, and with it, if asked, a block on whoever posted it.</summary>
    [HttpPost("reports")]
    [EnableRateLimiting(HardeningExtensions.ReportPolicy)]
    public async Task<ActionResult<GigReportAnswerDto>> Report([FromBody] GigReportSaveDto request, CancellationToken ct)
        => Ok(await _moderation.ReportAsync(User.UserId(), request, ct));

    /// <summary>Stops seeing whoever posted a listing or a card, and stops them seeing the caller.</summary>
    [HttpPost("blocks")]
    [EnableRateLimiting(HardeningExtensions.ReportPolicy)]
    public async Task<IActionResult> Block([FromBody] GigBlockSaveDto request, CancellationToken ct)
    {
        await _moderation.BlockAsync(User.UserId(), request, ct);

        return NoContent();
    }

    [HttpGet("blocks")]
    public async Task<ActionResult<GigBlockDto[]>> Blocks(CancellationToken ct)
        => Ok(await _moderation.BlocksAsync(User.UserId(), ct));

    [HttpDelete("blocks/{id:int}")]
    public async Task<IActionResult> Unblock(int id, CancellationToken ct)
    {
        await _moderation.UnblockAsync(User.UserId(), id, ct);

        return NoContent();
    }
}
