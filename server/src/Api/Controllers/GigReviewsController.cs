using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;

using Shifter.Application.Features.Gigs;

namespace Shifter.Api.Controllers;

/// <summary>Reviews after a gig, and the standing they add up to.</summary>
[Authorize]
[Route("shifter/v1/gigs")]
[Tags(ApiTags.Gigs)]
public class GigReviewsController : ControllerBase
{
    private readonly GigService _gigs;

    public GigReviewsController(GigService gigs) => _gigs = gigs;

    [HttpPost("{id:int}/reviews")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<ActionResult<ReviewDto>> Review(int id, [FromBody] ReviewSaveDto request, CancellationToken ct)
        => Ok(await _gigs.ReviewAsync(User.UserId(), id, request, ct));

    /// <summary>Somebody's standing on the board.</summary>
    [HttpGet("reputation/{userId:int}")]
    public async Task<ActionResult<ReputationDto>> Reputation(int userId, CancellationToken ct)
        => Ok(await _gigs.ReputationAsync(userId, User.UserId(), ct));

    [HttpGet("reviews/pending")]
    public async Task<ActionResult<PendingReviewDto[]>> PendingReviews(CancellationToken ct)
        => Ok(await _gigs.PendingReviewsAsync(User.UserId(), ct));
}
