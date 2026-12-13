using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;

using Shifter.Application.Features.Gigs;

namespace Shifter.Api.Controllers;

/// <summary>What the board pays: the market for a job in a city, and where the caller sits in it.</summary>
[Authorize]
[Route("shifter/v1/gigs")]
[Tags(ApiTags.Gigs)]
public class GigMarketController : ControllerBase
{
    private readonly MarketService _market;
    private readonly CityCompareService _cities;

    public GigMarketController(MarketService market, CityCompareService cities)
    {
        _market = market;
        _cities = cities;
    }

    /// <summary>What the board pays for a job in a city, and where the caller sits in it.</summary>
    [HttpGet("cities")]
    public async Task<IActionResult> Cities(CancellationToken ct)
        => Ok((await _cities.ReadAsync(User.UserId(), ct)).Select(row => new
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
            User.UserId(), (city ?? string.Empty).Trim(), GigRules.ParseCategory(category), ct);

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
}
