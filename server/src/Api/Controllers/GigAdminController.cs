
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Gigs;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>The team's hand on the gig board: the complaints, and taking things down or putting them back. Only the accounts named in Moderation:AdminUserIds reach any of it; everybody else is told it is not there.</summary>
[Authorize]
[Route("shifter/v1/admin/gigs")]
public class GigAdminController : ControllerBase
{
    private readonly GigModeration _moderation;

    public GigAdminController(GigModeration moderation) => _moderation = moderation;

    /// <summary>The newest complaints first; the open ones only unless all is asked for.</summary>
    [HttpGet("reports")]
    public async Task<ActionResult<GigReportRowDto[]>> Reports([FromQuery] bool all, CancellationToken ct)
        => Ok(await _moderation.ReportsAsync(User.UserId(), all, ct));

    /// <summary>Looked at, and nothing to do.</summary>
    [HttpPost("reports/{id:int}/resolve")]
    public async Task<IActionResult> Resolve(int id, CancellationToken ct)
    {
        await _moderation.ResolveAsync(User.UserId(), id, ct);

        return NoContent();
    }

    [HttpPost("listings/{id:int}/hide")]
    public async Task<IActionResult> HideListing(int id, CancellationToken ct)
    {
        await _moderation.SetListingHiddenAsync(User.UserId(), id, hidden: true, ct);

        return NoContent();
    }

    [HttpPost("listings/{id:int}/restore")]
    public async Task<IActionResult> RestoreListing(int id, CancellationToken ct)
    {
        await _moderation.SetListingHiddenAsync(User.UserId(), id, hidden: false, ct);

        return NoContent();
    }

    [HttpPost("seekers/{id:int}/hide")]
    public async Task<IActionResult> HideSeeker(int id, CancellationToken ct)
    {
        await _moderation.SetSeekerHiddenAsync(User.UserId(), id, hidden: true, ct);

        return NoContent();
    }

    [HttpPost("seekers/{id:int}/restore")]
    public async Task<IActionResult> RestoreSeeker(int id, CancellationToken ct)
    {
        await _moderation.SetSeekerHiddenAsync(User.UserId(), id, hidden: false, ct);

        return NoContent();
    }

    [HttpDelete("reviews/{id:int}")]
    public async Task<IActionResult> DeleteReview(int id, CancellationToken ct)
    {
        await _moderation.DeleteReviewAsync(User.UserId(), id, ct);

        return NoContent();
    }

    /// <summary>Closes the board to an account: it cannot post, answer or open contacts there, and what it posted leaves the board.</summary>
    [HttpPost("users/{id:int}/ban")]
    public async Task<IActionResult> Ban(int id, CancellationToken ct)
    {
        await _moderation.SetBannedAsync(User.UserId(), id, banned: true, ct);

        return NoContent();
    }

    [HttpDelete("users/{id:int}/ban")]
    public async Task<IActionResult> Unban(int id, CancellationToken ct)
    {
        await _moderation.SetBannedAsync(User.UserId(), id, banned: false, ct);

        return NoContent();
    }
}
