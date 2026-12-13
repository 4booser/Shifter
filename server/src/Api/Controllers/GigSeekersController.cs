using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;

using Shifter.Application.Features.Gigs;

namespace Shifter.Api.Controllers;

/// <summary>The cards of people looking for work: the list, how to reach one, and the caller's own.</summary>
[Authorize]
[Route("shifter/v1/gigs")]
[Tags(ApiTags.Gigs)]
public class GigSeekersController : ControllerBase
{
    private readonly GigService _gigs;

    public GigSeekersController(GigService gigs) => _gigs = gigs;

    /// <summary>The people looking for work. A list of who they are; how to reach any one of them is the next route.</summary>
    [HttpGet("seekers")]
    public async Task<ActionResult<SeekerDto[]>> Seekers(
        [FromQuery] string? category, [FromQuery] string? city,
        [FromQuery] string? employment, CancellationToken ct)
        => Ok(await _gigs.SeekersAsync(User.UserId(), category, city, employment, ct));

    /// <summary>How to reach the person on one card.</summary>
    [HttpGet("seekers/{id:int}/contact")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<ActionResult<SeekerContactDto>> SeekerContact(int id, CancellationToken ct)
        => Ok(await _gigs.SeekerContactAsync(User.UserId(), id, ct));

    [HttpGet("seeker")]
    [AlsoAnswers(typeof(NoSeekerDto))]
    public async Task<ActionResult<SeekerDto>> MySeeker(CancellationToken ct)
        => Ok(await _gigs.MySeekerAsync(User.UserId(), ct) as object ?? new NoSeekerDto());

    [HttpPut("seeker")]
    public async Task<ActionResult<SeekerDto>> SaveSeeker([FromBody] SeekerSaveDto request, CancellationToken ct)
        => Ok(await _gigs.SaveSeekerAsync(User.UserId(), request, ct));
}

/// <summary>The caller's card where they have none: an empty object.</summary>
public record NoSeekerDto;
