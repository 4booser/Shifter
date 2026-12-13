using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;

namespace Shifter.Api.Controllers;

// Authenticated by default: anything added here is protected unless it opts out
// with [AllowAnonymous], so a new endpoint cannot be left open by forgetting an
// attribute.
//
// These answer to the general limit: nothing here is a password or a code.
/// <summary>The few settings of an account that have always lived under auth: the monthly goal, the tip jar, saved colours and the rest between shifts.</summary>
[Authorize]
[Route("shifter/v1/auth")]
[Tags(ApiTags.Auth)]
public class AuthSettingsController : ControllerBase
{
    [HttpGet]
    [Route("goal")]
    public async Task<ActionResult<GoalDto>> GetGoal(
        [FromServices] Shifter.Application.Common.Repositories.IUserQuery users,
        CancellationToken ct)
    {
        var user = await users.GetByIdAsync(User.UserId(), ct)
            ?? throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return Ok(new GoalDto(user.MonthlyGoal));
    }

    public record GoalDto(decimal? monthly_goal);

    [HttpPut]
    [Route("goal")]
    public async Task<ActionResult<GoalDto>> SetGoal(
        [FromBody] GoalDto request,
        [FromServices] Shifter.Application.Common.Repositories.IUserCommand users,
        [FromServices] Shifter.Application.Common.Repositories.IUserQuery query,
        CancellationToken ct)
    {
        if (request.monthly_goal < 0)
            throw new Shifter.Application.Common.Exceptions.ValidationException(
                "Goal cannot be negative.", ErrorCodes.MoneyNegative);

        await users.SetMonthlyGoalAsync(User.UserId(), request.monthly_goal, ct);

        return Ok(new GoalDto(request.monthly_goal));
    }

    public record TipJarDto(decimal percent, decimal goal);

    /// <summary>A share of tips to put aside.</summary>
    [HttpPut]
    [Route("tip-jar")]
    public async Task<ActionResult<TipJarDto>> SetTipJar(
        [FromBody] TipJarDto request,
        [FromServices] Shifter.Application.Common.Repositories.IUserCommand users,
        [FromServices] Shifter.Application.Common.Time.UserToday today,
        CancellationToken ct)
    {
        if (request.percent is < 0 or > 100)
            throw new Shifter.Application.Common.Exceptions.ValidationException(
                "The share must be between 0 and 100 percent.", ErrorCodes.PercentRange);

        if (request.goal < 0)
            throw new Shifter.Application.Common.Exceptions.ValidationException(
                "A goal cannot be negative.", ErrorCodes.MoneyNegative);

        await users.SetTipJarAsync(
            User.UserId(), request.percent, request.goal, await today.OfAsync(User.UserId(), ct), ct);

        return Ok(new TipJarDto(request.percent, request.goal));
    }

    public record TipJarStateDto(
        decimal percent,
        decimal goal,
        /// <summary>Tips earned since the rule started.</summary>
        decimal tips_since,
        /// <summary>The share of them: what should be in the jar by now.</summary>
        decimal saved,
        int days,
        DateOnly? from,
        /// <summary>When the goal is reached at this pace, where that can be said.</summary>
        DateOnly? reaches);

    /// <summary>What the rule says should have been put aside by now.</summary>
    [HttpGet]
    [Route("tip-jar")]
    public async Task<ActionResult<TipJarStateDto>> GetTipJar(
        [FromServices] Shifter.Application.Common.Repositories.IUserQuery users,
        [FromServices] Shifter.Application.Features.Business.Services.Interfaces.IDayHandler days,
        [FromServices] Shifter.Application.Common.Time.UserToday userToday,
        CancellationToken ct)
    {
        var user = await users.GetByIdAsync(User.UserId(), ct)
            ?? throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        var today = await userToday.OfAsync(User.UserId(), ct);

        if (user.TipSavePercent <= 0 || user.TipSaveFrom is not DateOnly from)
        {
            return Ok(new TipJarStateDto(0m, user.TipSaveGoal, 0m, 0m, 0, null, null));
        }

        var range = await days.ListAsync(User.UserId(), from, today, ct);
        var tips = range.days.Sum(day => day.tips ?? 0m);

        var state = Shifter.Domain.Entities.TipJar.Since(
            user.TipSavePercent, user.TipSaveGoal, tips, from, today);

        return Ok(new TipJarStateDto(
            state.Percent,
            state.Goal,
            state.TipsSince,
            state.Saved,
            state.Days,
            from,
            Shifter.Domain.Entities.TipJar.Reaches(state, today)));
    }

    /// <summary>The colours somebody saved to reuse.</summary>
    [HttpPut]
    [Route("colours")]
    public async Task<ActionResult<PresetsDto>> SetColours(
        [FromBody] PresetsDto request,
        [FromServices] Shifter.Application.Common.Repositories.IUserCommand users,
        CancellationToken ct)
    {
        var colours = (request.colours ?? [])
            .Select(colour => colour?.Trim().ToUpperInvariant() ?? string.Empty)
            .Where(colour => System.Text.RegularExpressions.Regex.IsMatch(colour, "^#[0-9A-F]{6}$"))
            .Distinct()
            .Take(24)
            .ToArray();

        await users.SetColourPresetsAsync(
            User.UserId(), System.Text.Json.JsonSerializer.Serialize(colours), ct);

        return Ok(new PresetsDto(colours));
    }

    public record RestDto(double rest_hours);

    public record PresetsDto(string[] colours);

    /// <summary>How much rest between shifts this person counts as enough.</summary>
    [HttpPut]
    [Route("rest")]
    public async Task<ActionResult<RestDto>> SetRest(
        [FromBody] RestDto request,
        [FromServices] Shifter.Application.Common.Repositories.IUserCommand users,
        CancellationToken ct)
    {
        if (request.rest_hours is < 1 or > 24)
            throw new Shifter.Application.Common.Exceptions.ValidationException(
                "Rest must be between 1 and 24 hours.", ErrorCodes.RestRange);

        await users.SetRestHoursAsync(User.UserId(), request.rest_hours, ct);

        return Ok(new RestDto(request.rest_hours));
    }
}
