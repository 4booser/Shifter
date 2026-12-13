
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Features.Tax;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>Somebody's own tax arrangement, in their own numbers.</summary>
[Authorize]
[Route("shifter/v1/tax")]
public class TaxController : ControllerBase
{
    private readonly TaxService _tax;
    private readonly TaxProfiles _profiles;

    public TaxController(TaxService tax, TaxProfiles profiles)
    {
        _tax = tax;
        _profiles = profiles;
    }

    [HttpGet("{year:int}")]
    [AlsoAnswers(typeof(NoTaxProfileDto))]
    public async Task<ActionResult<TaxReadingDto>> Read(
        int year,
        [FromQuery] DateOnly? today,
        [FromQuery(Name = "base")] string? baseCurrency,
        [FromServices] Shifter.Application.Common.Time.UserToday userToday,
        CancellationToken ct)
    {
        var reading = await _tax.ReadAsync(
            User.UserId(), year, today ?? await userToday.OfAsync(User.UserId(), ct), ct, baseCurrency);

        // No profile is not an empty profile. A client shown zeroes would draw
        // a tax bill of nothing for somebody who has told us nothing.
        if (reading is null) return Ok(new NoTaxProfileDto(null));

        return Ok(new TaxReadingDto(
            new TaxProfileReadDto(
                reading.Profile.Name,
                reading.Profile.Year,
                reading.Profile.Percent,
                reading.Profile.FixedMonthly,
                reading.Profile.SocialMonthly,
                reading.Profile.AnnualLimit,
                reading.Profile.Basis),
            reading.Figures.Income,
            reading.Figures.OnIncome,
            reading.Figures.Flat,
            reading.Figures.Social,
            reading.Figures.Total,
            reading.Figures.LimitUsed,
            reading.Figures.LimitOn?.ToString("yyyy-MM-dd"),
            reading.Fell,
            reading.Income.Currency,
            reading.Income.Currencies,
            reading.Income.Unconverted));
    }

    [HttpPut]
    public async Task<ActionResult<TaxProfileSavedDto>> Save(
        [FromBody] TaxProfiles.SaveDto request, CancellationToken ct)
    {
        var saved = await _profiles.SaveAsync(User.UserId(), request, ct);

        return Ok(new TaxProfileSavedDto(saved.Name, saved.Year));
    }

    [HttpDelete("{year:int}")]
    public async Task<IActionResult> Delete(int year, CancellationToken ct)
    {
        await _profiles.DeleteAsync(User.UserId(), year, ct);

        return NoContent();
    }
}

/// <summary>A year's tax by the person's own arrangement: the profile, the income it is worked out from, and what that costs.</summary>
public record TaxReadingDto(
    TaxProfileReadDto profile,
    decimal income,
    /// <summary>Tax by the rate they entered. Null where they entered none.</summary>
    decimal? on_income,
    /// <summary>Flat charges for the months elapsed. Null where there are none.</summary>
    decimal? flat,
    decimal? social,
    decimal total,
    /// <summary>Share of their stated ceiling used, 0..1. Null without one, or where some money could not be converted.</summary>
    decimal? limit_used,
    /// <summary>Roughly when the ceiling is reached at the pace so far, "yyyy-MM-dd".</summary>
    string? limit_on,
    /// <summary>They asked for money received and have recorded none, so this is earnings instead. Said out loud: a zero would read as a quiet year rather than as an empty ledger.</summary>
    bool fell_back_to_earned,
    /// <summary>The currency the income and everything worked out from it are in.</summary>
    string currency,
    /// <summary>Every currency the money came in.</summary>
    string[] currencies,
    /// <summary>The currencies that could not be converted and are left out of the income. With any of them, the share of the ceiling is not given: it would be read off a figure known to be short.</summary>
    string[] unconverted);

/// <summary>Somebody's tax arrangement for one year, in their own numbers.</summary>
public record TaxProfileReadDto(
    string name,
    int year,
    decimal? percent,
    decimal? fixed_monthly,
    decimal? social_monthly,
    decimal? annual_limit,
    /// <summary>"paid" counts money recorded as received, "earned" counts what the shifts earned.</summary>
    string basis);

/// <summary>The answer for a year with no tax profile: a profile that is null.</summary>
/// <remarks>No profile is not an empty profile. A client shown zeroes would draw a tax bill of nothing for somebody who has told us nothing.</remarks>
public record NoTaxProfileDto(TaxProfileReadDto? profile);

/// <summary>Which profile was saved: its name and year.</summary>
public record TaxProfileSavedDto(string name, int year);
