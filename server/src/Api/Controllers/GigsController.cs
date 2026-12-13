using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;

using Shifter.Application.Features.Gigs;
using Shifter.Domain.Entities;

namespace Shifter.Api.Controllers;

// The board is served by a controller per part of it, all under the one route and the Gigs tag the clients' types
// are generated under: the listings here, the market, replies, reviews, the seekers' cards and complaints apart.
/// <summary>The freelance shift board: its listings, posted, edited, closed and shown.</summary>
[Authorize]
[Route("shifter/v1/gigs")]
[Tags(ApiTags.Gigs)]
public class GigsController : ControllerBase
{
    private readonly GigService _gigs;

    public GigsController(GigService gigs) => _gigs = gigs;

    /// <summary>The board, a page at a time: <paramref name="limit"/> listings from <paramref name="offset"/>, nearest
    /// first. A page shorter than the limit is the last one.</summary>
    [HttpGet]
    public async Task<ActionResult<GigDto[]>> Board(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to,
        [FromQuery] string? category, [FromQuery] string? city,
        [FromQuery] string? employment, CancellationToken ct,
        [FromQuery] int? offset = null, [FromQuery] int? limit = null)
        => Ok(await _gigs.BoardAsync(User.UserId(), from, to, category, city, employment, ct, offset, limit));

    /// <summary>One photo of a listing's venue, at the address the listing gave for it.</summary>
    /// <remarks>Open without a sign-in: an image tag and a phone's image view send no token. The address is random
    /// and names one picture that never changes, so whoever has fetched it keeps it for a year and asks again only
    /// to hear that nothing changed.</remarks>
    [AllowAnonymous]
    [EnableRateLimiting(HardeningExtensions.PhotoPolicy)]
    [HttpGet("photos/{key:length(32)}")]
    public async Task<IActionResult> Photo(string key, CancellationToken ct)
    {
        var tag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{key}\"");

        // Answered before the database is asked: the picture behind a key is
        // the same picture for as long as the key exists.
        if (Request.Headers.IfNoneMatch.ToString().Contains(tag.Tag.ToString(), StringComparison.Ordinal))
        {
            Response.Headers.CacheControl = KeptForAYear;
            Response.Headers.ETag = tag.ToString();

            return StatusCode(StatusCodes.Status304NotModified);
        }

        var data = await _gigs.PhotoAsync(key, ct);

        if (data is null) return NotFound();

        Response.Headers.CacheControl = KeptForAYear;

        return File(data, "image/jpeg", lastModified: null, entityTag: tag);
    }

    /// <summary>How a photo at a key of its own may be kept.</summary>
    public const string KeptForAYear = "public, max-age=31536000, immutable";

    /// <summary>A listing may travel with all its photographs inside it, and a full set of them at the size each is allowed is more than a request may otherwise carry. The rest is for the words. A listing edited without new photos sends their addresses instead.</summary>
    private const int SaveBytes = GigListing.MaxPhotos * GigListing.PhotoBudget + 80_000;

    [HttpPost]
    [RequestSizeLimit(SaveBytes)]
    public async Task<ActionResult<GigDto>> Create([FromBody] GigSaveDto request, CancellationToken ct)
        => Ok(await _gigs.SaveAsync(User.UserId(), null, request, ct));

    [HttpPut("{id:int}")]
    [RequestSizeLimit(SaveBytes)]
    public async Task<ActionResult<GigDto>> Update(int id, [FromBody] GigSaveDto request, CancellationToken ct)
        => Ok(await _gigs.SaveAsync(User.UserId(), id, request, ct));

    [HttpPut("{id:int}/status")]
    public async Task<ActionResult<GigDto>> SetStatus(int id, [FromBody] GigStatusDto request, CancellationToken ct)
        => Ok(await _gigs.SetStatusAsync(User.UserId(), id, request.status, ct));

    [HttpGet("mine")]
    public async Task<ActionResult<GigWithResponsesDto[]>> Mine(CancellationToken ct)
        => Ok(await _gigs.MineAsync(User.UserId(), ct));

    [HttpGet("known-workers")]
    public async Task<ActionResult<KnownWorkerDto[]>> KnownWorkers(CancellationToken ct)
        => Ok(await _gigs.KnownWorkersAsync(User.UserId(), ct));

    [HttpPost("{id:int}/invite/{inviteeUserId:int}")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<IActionResult> Invite(int id, int inviteeUserId, CancellationToken ct)
    {
        await _gigs.InviteAsync(User.UserId(), id, inviteeUserId, ct);

        return NoContent();
    }
}

public record GigStatusDto(string? status);
