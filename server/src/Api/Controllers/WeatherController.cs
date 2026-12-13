
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Features.Weather;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>Somebody's own record read against the sky over their own place.</summary>
[Authorize]
[Route("shifter/v1/weather")]
public class WeatherController : ControllerBase
{
    private readonly WeatherService _weather;

    public WeatherController(WeatherService weather) => _weather = weather;

    [HttpGet("effect")]
    public async Task<ActionResult<WeatherEffectDto>> Effect(
        [FromQuery] DateOnly? today, [FromServices] Shifter.Application.Common.Time.UserToday userToday, CancellationToken ct)
    {
        var readings = await _weather.ReadAsync(
            User.UserId(), today ?? await userToday.OfAsync(User.UserId(), ct), ct);

        return Ok(new WeatherEffectDto(readings.Select(reading => new PlaceWeatherDto(
            reading.LocationId,
            reading.Place,
            reading.Verdict.WetDays,
            reading.Verdict.DryDays,
            reading.Verdict.WetPerHour,
            reading.Verdict.DryPerHour,
            reading.Verdict.Percent,
            reading.Verdict.Worth))));
    }
}

/// <summary>Each place with enough recorded weather, read for what rain does to the tips there.</summary>
public record WeatherEffectDto(IEnumerable<PlaceWeatherDto> places);

/// <summary>Tips per hour at one place on wet days against dry ones.</summary>
public record PlaceWeatherDto(
    int location_id,
    string place,
    int wet_days,
    int dry_days,
    decimal wet_per_hour,
    decimal dry_per_hour,
    /// <summary>Signed: −18 means wet days ran eighteen per cent lower.</summary>
    int percent,
    /// <summary>Whether the gap is big enough to say out loud. The client is told rather than left to invent its own threshold and disagree with every other screen about what counts.</summary>
    bool worth);
