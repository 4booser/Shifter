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
    public async Task<ActionResult<CityPayDto[]>> Cities(CancellationToken ct)
        => Ok((await _cities.ReadAsync(User.UserId(), ct)).Select(row => new CityPayDto(
            row.City,
            row.Hours,
            row.Days,
            row.PerHour,
            row.Market is null ? null : new CityMarketDto(
                row.Market.Median,
                row.Market.Low,
                row.Market.High,
                row.Market.Employers,
                row.Market.Listings))));

    [HttpGet("market")]
    public async Task<ActionResult<MarketReadingDto>> Market(
        [FromQuery] string city, [FromQuery] string category, CancellationToken ct)
    {
        var reading = await _market.ReadAsync(
            User.UserId(), (city ?? string.Empty).Trim(), GigRules.ParseCategory(category), ct);

        return Ok(new MarketReadingDto(
            reading.Band?.Median,
            reading.Band?.Low,
            reading.Band?.High,
            reading.Band?.Employers,
            reading.Band?.Listings,
            reading.Mine,
            reading.Standing));
    }
}

/// <summary>The caller's own hourly pay in one city, beside what the board pays there.</summary>
public record CityPayDto(
    string city,
    double hours,
    int days,
    decimal per_hour,
    /// <summary>Null where the board cannot carry a public number for the city.</summary>
    CityMarketDto? market);

/// <summary>What the board pays by the hour in a city: the median, the quartiles, and how many employers and listings it was read from.</summary>
public record CityMarketDto(decimal median, decimal low, decimal high, int employers, int listings);

/// <summary>What the board pays for a job in a city, and where the caller sits in it.</summary>
/// <remarks>
/// Null all the way down where there are not enough separate employers behind
/// the number. A client cannot round a null up into a confident figure the way
/// it can round a zero.
/// </remarks>
public record MarketReadingDto(
    decimal? median,
    decimal? low,
    decimal? high,
    int? employers,
    int? listings,
    /// <summary>The caller's own average hourly rate, where they are paid by the hour.</summary>
    decimal? mine,
    string? standing);
