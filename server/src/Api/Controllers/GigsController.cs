using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Gigs;
using Shifter.Domain.Entities;

namespace Shifter.Api.Controllers;

/// <summary>The freelance shift board.</summary>
[Authorize]
[Route("shifter/v1/gigs")]
public class GigsController : ControllerBase
{
    private readonly GigService _gigs;
    private readonly MarketService _market;
    private readonly CityCompareService _cities;
    private readonly GigModeration _moderation;

    public GigsController(GigService gigs, MarketService market, CityCompareService cities, GigModeration moderation)
    {
        _gigs = gigs;
        _market = market;
        _cities = cities;
        _moderation = moderation;
    }

    /// <summary>What the board pays for a job in a city, and where the caller sits in it.</summary>
    [HttpGet("cities")]
    public async Task<IActionResult> Cities(CancellationToken ct)
        => Ok((await _cities.ReadAsync(UserId(), ct)).Select(row => new
        {
            city = row.City,
            hours = row.Hours,
            days = row.Days,
            per_hour = row.PerHour,
            market = row.Market is null ? null : new
            {
                median = row.Market.Median,
                low = row.Market.Low,
                high = row.Market.High,
                employers = row.Market.Employers,
                listings = row.Market.Listings,
            },
        }));

    [HttpGet("market")]
    public async Task<IActionResult> Market(
        [FromQuery] string city, [FromQuery] string category, CancellationToken ct)
    {
        var reading = await _market.ReadAsync(
            UserId(), (city ?? string.Empty).Trim(), GigRules.ParseCategory(category), ct);

        return Ok(new
        {
            // Null all the way down where there are not enough separate
            // employers behind the number. A client cannot round a null up
            // into a confident figure the way it can round a zero.
            median = reading.Band?.Median,
            low = reading.Band?.Low,
            high = reading.Band?.High,
            employers = reading.Band?.Employers,
            listings = reading.Band?.Listings,
            mine = reading.Mine,
            standing = reading.Standing,
        });
    }

    /// <summary>The board, a page at a time: <paramref name="limit"/> listings from <paramref name="offset"/>, nearest
    /// first. A page shorter than the limit is the last one.</summary>
    [HttpGet]
    public async Task<IActionResult> Board(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to,
        [FromQuery] string? category, [FromQuery] string? city,
        [FromQuery] string? employment, CancellationToken ct,
        [FromQuery] int? offset = null, [FromQuery] int? limit = null)
        => Ok(await _gigs.BoardAsync(UserId(), from, to, category, city, employment, ct, offset, limit));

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
    public async Task<IActionResult> Create([FromBody] GigSaveDto request, CancellationToken ct)
        => Ok(await _gigs.SaveAsync(UserId(), null, request, ct));

    [HttpPut("{id:int}")]
    [RequestSizeLimit(SaveBytes)]
    public async Task<IActionResult> Update(int id, [FromBody] GigSaveDto request, CancellationToken ct)
        => Ok(await _gigs.SaveAsync(UserId(), id, request, ct));

    [HttpPut("{id:int}/status")]
    public async Task<IActionResult> SetStatus(int id, [FromBody] GigStatusDto request, CancellationToken ct)
        => Ok(await _gigs.SetStatusAsync(UserId(), id, request.status, ct));

    [HttpGet("known-workers")]
    public async Task<IActionResult> KnownWorkers(CancellationToken ct)
        => Ok(await _gigs.KnownWorkersAsync(UserId(), ct));

    [HttpPost("{id:int}/invite/{inviteeUserId:int}")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<IActionResult> Invite(int id, int inviteeUserId, CancellationToken ct)
    {
        await _gigs.InviteAsync(UserId(), id, inviteeUserId, ct);

        return NoContent();
    }

    [HttpPost("{id:int}/reviews")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<IActionResult> Review(int id, [FromBody] ReviewSaveDto request, CancellationToken ct)
        => Ok(await _gigs.ReviewAsync(UserId(), id, request, ct));

    /// <summary>Somebody's standing on the board.</summary>
    [HttpGet("reputation/{userId:int}")]
    public async Task<IActionResult> Reputation(int userId, CancellationToken ct)
        => Ok(await _gigs.ReputationAsync(userId, UserId(), ct));

    [HttpGet("reviews/pending")]
    public async Task<IActionResult> PendingReviews(CancellationToken ct)
        => Ok(await _gigs.PendingReviewsAsync(UserId(), ct));

    /// <summary>The people looking for work. A list of who they are; how to reach any one of them is the next route.</summary>
    [HttpGet("seekers")]
    public async Task<IActionResult> Seekers(
        [FromQuery] string? category, [FromQuery] string? city,
        [FromQuery] string? employment, CancellationToken ct)
        => Ok(await _gigs.SeekersAsync(UserId(), category, city, employment, ct));

    /// <summary>How to reach the person on one card.</summary>
    [HttpGet("seekers/{id:int}/contact")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<IActionResult> SeekerContact(int id, CancellationToken ct)
        => Ok(await _gigs.SeekerContactAsync(UserId(), id, ct));

    [HttpGet("seeker")]
    public async Task<IActionResult> MySeeker(CancellationToken ct)
        => Ok(await _gigs.MySeekerAsync(UserId(), ct) as object ?? new { });

    [HttpPut("seeker")]
    public async Task<IActionResult> SaveSeeker([FromBody] SeekerSaveDto request, CancellationToken ct)
        => Ok(await _gigs.SaveSeekerAsync(UserId(), request, ct));

    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
        => Ok(await _gigs.MineAsync(UserId(), ct));

    [HttpGet("replies")]
    public async Task<IActionResult> MyReplies(CancellationToken ct)
        => Ok(await _gigs.MyRepliesAsync(UserId(), ct));

    [HttpPost("{id:int}/respond")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<IActionResult> Respond(int id, [FromBody] GigRespondDto request, CancellationToken ct)
        => Ok(await _gigs.RespondAsync(UserId(), id, request, ct));

    /// <summary>The person's yes on a quiet reply: their contacts go to the venue now.</summary>
    [HttpPost("{id:int}/respond/open")]
    [EnableRateLimiting(HardeningExtensions.ContactPolicy)]
    public async Task<IActionResult> Open(int id, [FromBody] GigRespondDto request, CancellationToken ct)
        => Ok(await _gigs.OpenAsync(UserId(), id, request, ct));

    [HttpDelete("{id:int}/respond")]
    public async Task<IActionResult> Withdraw(int id, CancellationToken ct)
    {
        await _gigs.WithdrawAsync(UserId(), id, ct);

        return NoContent();
    }

    [HttpPost("{id:int}/replies/{replyId:int}/accept")]
    public async Task<IActionResult> Accept(
        int id, int replyId, [FromBody] GigAcceptDto? request, CancellationToken ct)
        => Ok(await _gigs.AcceptAsync(UserId(), id, replyId, request, ct));

    /// <summary>A complaint about a listing, a card or a review, and with it, if asked, a block on whoever posted it.</summary>
    [HttpPost("reports")]
    [EnableRateLimiting(HardeningExtensions.ReportPolicy)]
    public async Task<IActionResult> Report([FromBody] GigReportSaveDto request, CancellationToken ct)
        => Ok(await _moderation.ReportAsync(UserId(), request, ct));

    /// <summary>Stops seeing whoever posted a listing or a card, and stops them seeing the caller.</summary>
    [HttpPost("blocks")]
    [EnableRateLimiting(HardeningExtensions.ReportPolicy)]
    public async Task<IActionResult> Block([FromBody] GigBlockSaveDto request, CancellationToken ct)
    {
        await _moderation.BlockAsync(UserId(), request, ct);

        return NoContent();
    }

    [HttpGet("blocks")]
    public async Task<IActionResult> Blocks(CancellationToken ct)
        => Ok(await _moderation.BlocksAsync(UserId(), ct));

    [HttpDelete("blocks/{id:int}")]
    public async Task<IActionResult> Unblock(int id, CancellationToken ct)
    {
        await _moderation.UnblockAsync(UserId(), id, ct);

        return NoContent();
    }

    private int UserId()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(id, out var userId))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return userId;
    }
}

public record GigStatusDto(string? status);
