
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
    public async Task<IActionResult> Read(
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
        if (reading is null) return Ok(new { profile = (object?)null });

        return Ok(new
        {
            profile = new
            {
                name = reading.Profile.Name,
                year = reading.Profile.Year,
                percent = reading.Profile.Percent,
                fixed_monthly = reading.Profile.FixedMonthly,
                social_monthly = reading.Profile.SocialMonthly,
                annual_limit = reading.Profile.AnnualLimit,
                basis = reading.Profile.Basis,
            },
            income = reading.Figures.Income,
            on_income = reading.Figures.OnIncome,
            flat = reading.Figures.Flat,
            social = reading.Figures.Social,
            total = reading.Figures.Total,
            limit_used = reading.Figures.LimitUsed,
            limit_on = reading.Figures.LimitOn?.ToString("yyyy-MM-dd"),
            // They asked for money received and have recorded none, so this is
            // earnings instead. Said out loud: a zero would read as a quiet
            // year rather than as an empty ledger.
            fell_back_to_earned = reading.Fell,
            // The currency the income and everything worked out from it are
            // in, every currency the money came in, and those that could not
            // be converted and are left out of the income. With any of the
            // last, the share of the ceiling is not given: it would be read
            // off a figure known to be short.
            currency = reading.Income.Currency,
            currencies = reading.Income.Currencies,
            unconverted = reading.Income.Unconverted,
        });
    }

    [HttpPut]
    public async Task<IActionResult> Save(
        [FromBody] TaxProfiles.SaveDto request, CancellationToken ct)
    {
        var saved = await _profiles.SaveAsync(User.UserId(), request, ct);

        return Ok(new { saved.Name, saved.Year });
    }

    [HttpDelete("{year:int}")]
    public async Task<IActionResult> Delete(int year, CancellationToken ct)
    {
        await _profiles.DeleteAsync(User.UserId(), year, ct);

        return NoContent();
    }
}
