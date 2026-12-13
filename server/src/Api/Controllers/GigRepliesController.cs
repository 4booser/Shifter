using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;

using Shifter.Application.Features.Gigs;

namespace Shifter.Api.Controllers;

/// <summary>Answering a listing, and the venue taking somebody on from the answers.</summary>
[Authorize]
[Route("shifter/v1/gigs")]
[Tags(ApiTags.Gigs)]
public class GigRepliesController : ControllerBase
{
    private readonly GigService _gigs;

    public GigRepliesController(GigService gigs) => _gigs = gigs;

    [HttpGet("replies")]
    public async Task<ActionResult<GigDto[]>> MyReplies(CancellationToken ct)
        => Ok(await _gigs.MyRepliesAsync(User.UserId(), ct));

    [HttpPost("{id:int}/respond")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<ActionResult<GigDto>> Respond(int id, [FromBody] GigRespondDto request, CancellationToken ct)
        => Ok(await _gigs.RespondAsync(User.UserId(), id, request, ct));

    /// <summary>The person's yes on a quiet reply: their contacts go to the venue now.</summary>
    [HttpPost("{id:int}/respond/open")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<ActionResult<GigDto>> Open(int id, [FromBody] GigRespondDto request, CancellationToken ct)
        => Ok(await _gigs.OpenAsync(User.UserId(), id, request, ct));

    [HttpDelete("{id:int}/respond")]
    public async Task<IActionResult> Withdraw(int id, CancellationToken ct)
    {
        await _gigs.WithdrawAsync(User.UserId(), id, ct);

        return NoContent();
    }

    [HttpPost("{id:int}/replies/{replyId:int}/accept")]
    public async Task<ActionResult<GigResponseDto>> Accept(
        int id, int replyId, [FromBody] GigAcceptDto? request, CancellationToken ct)
        => Ok(await _gigs.AcceptAsync(User.UserId(), id, replyId, request, ct));
}
