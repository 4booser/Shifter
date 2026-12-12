using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services;
using Shifter.Application.Features.Auth.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Authenticated by default: anything added here is protected unless it opts out
// with [AllowAnonymous], so a new endpoint cannot be left open by forgetting an
// attribute.
[Authorize]
[Route("shifter/v1/auth")]
public class AuthController : Controller
{
    // The stricter limit sits on each action where a password or a code is
    // tried, set or sent for, and on nothing else here. Renewing a session
    // presents a long random token nobody can guess, every open tab does it
    // every quarter of an hour, and unsigned it is counted by address: a bar's
    // whole crew behind one router would share ten a minute between them, and
    // the one refused would be signed out for it. That and the settings this
    // controller also happens to carry answer to the general limit.
    private readonly IMediator _mediator;
    private readonly Shifter.Application.Features.Auth.Services.PasswordResetService _resets;
    private readonly IWebHostEnvironment _environment;

    public AuthController(
        IMediator mediator,
        Shifter.Application.Features.Auth.Services.PasswordResetService resets,
        IWebHostEnvironment environment)
    {
        _mediator = mediator;
        _resets = resets;
        _environment = environment;
    }

    /// <summary>Always 202, known address or not: an endpoint that says "no such account" is an endpoint that enumerates…</summary>
    [HttpPost]
    [AllowAnonymous]
    [Route("password/forgot")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Forgot([FromBody] ForgotBody request, CancellationToken ct)
    {
        var token = await _resets.RequestAsync(request.email, _environment.IsDevelopment(), ct);

        return Accepted(token is null ? new { } : new { dev_token = token } as object);
    }

    [HttpPost]
    [AllowAnonymous]
    [Route("password/reset")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Reset([FromBody] ResetBody request, CancellationToken ct)
    {
        await _resets.RedeemAsync(request.token, request.password, ct);

        return NoContent();
    }

    [HttpPost]
    [AllowAnonymous]
    [Route("user/register")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult<AuthResponseDto>> Register(
        [FromBody] RegisterDto request,
        CancellationToken ct)
    {
        var result = await _mediator.Send(request, ct);

        return Ok(result);
    }

    [HttpPost]
    [AllowAnonymous]
    [Route("user/login")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult<AuthResponseDto>> Login(
        [FromBody] LoginDto request,
        CancellationToken ct)
    {
        try
        {
            return Ok(await _mediator.Send(request, ct));
        }
        catch (TwoFactorRequiredException challenge)
        {
            // 200 on purpose: the password was right, and the client's next
            // move is a code, not an error banner.
            return Ok(new TwoFactorChallengeDto(true, challenge.Ticket));
        }
    }

    /// <summary>What a right password with a second factor on answers instead of tokens: the ticket the code is sent back with.</summary>
    public record TwoFactorChallengeDto(bool two_factor_required, string ticket);

    /// <summary>The second half of a two-factor sign-in.</summary>
    [HttpPost]
    [AllowAnonymous]
    [Route("user/login/2fa")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult<AuthResponseDto>> LoginSecondFactor(
        [FromBody] SecondFactorBody request,
        [FromServices] TwoFactorService twoFactor,
        [FromServices] IAuthTokenIssuer issuer,
        CancellationToken ct)
    {
        var (id, login) = await twoFactor.RedeemAsync(request.ticket, request.code.Trim(), ct);

        return Ok(await issuer.IssueAsync(id, login, ct));
    }

    public record SecondFactorBody(string ticket, string code);

    public record CodeBody(string code);

    // ==== Managing the second factor ====

    [HttpPost]
    [Microsoft.AspNetCore.Authorization.Authorize]
    [Route("2fa/setup")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult<TwoFactorSetupDto>> TwoFactorSetup(
        [FromServices] TwoFactorService twoFactor,
        CancellationToken ct)
    {
        var (secret, url) = await twoFactor.BeginAsync(AuthenticatedUserId(), ct);

        return Ok(new TwoFactorSetupDto(secret, url));
    }

    public record TwoFactorSetupDto(string secret, string otpauth_url);

    public record BackupCodesDto(string[] backup_codes);

    [HttpPost]
    [Microsoft.AspNetCore.Authorization.Authorize]
    [Route("2fa/enable")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult<BackupCodesDto>> TwoFactorEnable(
        [FromBody] CodeBody request,
        [FromServices] TwoFactorService twoFactor,
        CancellationToken ct)
        => Ok(new BackupCodesDto(await twoFactor.EnableAsync(AuthenticatedUserId(), request.code.Trim(), ct)));

    [HttpPost]
    [Microsoft.AspNetCore.Authorization.Authorize]
    [Route("2fa/disable")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult> TwoFactorDisable(
        [FromBody] CodeBody request,
        [FromServices] TwoFactorService twoFactor,
        CancellationToken ct)
    {
        await twoFactor.DisableAsync(AuthenticatedUserId(), request.code.Trim(), ct);

        return NoContent();
    }

    private int AuthenticatedUserId()
    {
        var id = User.FindFirstValue(System.Security.Claims.ClaimTypes.NameIdentifier);

        if (!int.TryParse(id, out var userId))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return userId;
    }

    /// <summary>Trades a refresh token for a new pair.</summary>
    [HttpPost]
    [AllowAnonymous]
    [Route("refresh")]
    public async Task<ActionResult<AuthResponseDto>> Refresh(
        [FromBody] RefreshDto request,
        CancellationToken ct)
    {
        var result = await _mediator.Send(request, ct);

        return Ok(result);
    }

    /// <summary>One button for both cases: an unknown Google account is created, a known one is signed in.</summary>
    [HttpPost]
    [AllowAnonymous]
    [Route("google")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult<AuthResponseDto>> Google(
        [FromBody] GoogleSignInDto request,
        CancellationToken ct)
    {
        var result = await _mediator.Send(request, ct);

        return Ok(result);
    }

    /// <summary>Ends this session.</summary>
    [HttpPost]
    [AllowAnonymous]
    [Route("logout")]
    public async Task<ActionResult<LogoutResultDto>> Logout(
        [FromBody] LogoutDto request,
        CancellationToken ct)
    {
        var result = await _mediator.Send(request, ct);

        return Ok(result);
    }

    /// <summary>Ends every session on every device. Requires a live token.</summary>
    [HttpPost]
    [Route("logout/all")]
    public async Task<ActionResult<LogoutResultDto>> LogoutEverywhere(CancellationToken ct)
    {
        var result = await _mediator.Send(new LogoutEverywhereDto(CurrentUserId()), ct);

        return Ok(result);
    }

    /// <summary>Lets the client know whether to render the Google button.</summary>
    [HttpGet]
    [AllowAnonymous]
    [Route("google/config")]
    public ActionResult<GoogleConfigDto> GoogleConfig([FromServices] IConfiguration configuration)
    {
        // Without the web id the handler refuses every token, so the phones hide their button too.
        string? web = Blank(configuration["Google:ClientId"]);

        return Ok(new GoogleConfigDto(
            configuration["Google:ClientId"],
            web is null ? null : Blank(configuration["Google:IosClientId"]),
            web is null ? null : Blank(configuration["Google:AndroidClientId"])));
    }

    public record GoogleConfigDto(string? client_id, string? ios_client_id, string? android_client_id);

    private static string? Blank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;

    [HttpGet]
    [Route("goal")]
    public async Task<ActionResult<GoalDto>> GetGoal(
        [FromServices] Shifter.Infrastructure.Repositories.Interfaces.IUserQuery users,
        CancellationToken ct)
    {
        var user = await users.GetByIdAsync(CurrentUserId(), ct)
            ?? throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return Ok(new GoalDto(user.MonthlyGoal));
    }

    public record GoalDto(decimal? monthly_goal);

    [HttpPut]
    [Route("goal")]
    public async Task<ActionResult<GoalDto>> SetGoal(
        [FromBody] GoalDto request,
        [FromServices] Shifter.Infrastructure.Repositories.Interfaces.IUserCommand users,
        [FromServices] Shifter.Infrastructure.Repositories.Interfaces.IUserQuery query,
        CancellationToken ct)
    {
        if (request.monthly_goal < 0)
            throw new Shifter.Application.Common.Exceptions.ValidationException(
                "Goal cannot be negative.");

        await users.SetMonthlyGoalAsync(CurrentUserId(), request.monthly_goal, ct);

        return Ok(new GoalDto(request.monthly_goal));
    }

    public record TipJarDto(decimal percent, decimal goal);

    /// <summary>A share of tips to put aside.</summary>
    [HttpPut]
    [Route("tip-jar")]
    public async Task<ActionResult<TipJarDto>> SetTipJar(
        [FromBody] TipJarDto request,
        [FromServices] Shifter.Infrastructure.Repositories.Interfaces.IUserCommand users,
        [FromServices] Shifter.Application.Common.Time.UserToday today,
        CancellationToken ct)
    {
        if (request.percent is < 0 or > 100)
            throw new Shifter.Application.Common.Exceptions.ValidationException(
                "The share must be between 0 and 100 percent.");

        if (request.goal < 0)
            throw new Shifter.Application.Common.Exceptions.ValidationException(
                "A goal cannot be negative.");

        await users.SetTipJarAsync(
            CurrentUserId(), request.percent, request.goal, await today.OfAsync(CurrentUserId(), ct), ct);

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
        [FromServices] Shifter.Infrastructure.Repositories.Interfaces.IUserQuery users,
        [FromServices] Shifter.Application.Features.business.Services.Interfaces.IDayHandler days,
        [FromServices] Shifter.Application.Common.Time.UserToday userToday,
        CancellationToken ct)
    {
        var user = await users.GetByIdAsync(CurrentUserId(), ct)
            ?? throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        var today = await userToday.OfAsync(CurrentUserId(), ct);

        if (user.TipSavePercent <= 0 || user.TipSaveFrom is not DateOnly from)
        {
            return Ok(new TipJarStateDto(0m, user.TipSaveGoal, 0m, 0m, 0, null, null));
        }

        var range = await days.ListAsync(CurrentUserId(), from, today, ct);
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
        [FromServices] Shifter.Infrastructure.Repositories.Interfaces.IUserCommand users,
        CancellationToken ct)
    {
        var colours = (request.colours ?? [])
            .Select(colour => colour?.Trim().ToUpperInvariant() ?? string.Empty)
            .Where(colour => System.Text.RegularExpressions.Regex.IsMatch(colour, "^#[0-9A-F]{6}$"))
            .Distinct()
            .Take(24)
            .ToArray();

        await users.SetColourPresetsAsync(
            CurrentUserId(), System.Text.Json.JsonSerializer.Serialize(colours), ct);

        return Ok(new PresetsDto(colours));
    }

    public record RestDto(double rest_hours);

    public record PresetsDto(string[] colours);

    /// <summary>How much rest between shifts this person counts as enough.</summary>
    [HttpPut]
    [Route("rest")]
    public async Task<ActionResult<RestDto>> SetRest(
        [FromBody] RestDto request,
        [FromServices] Shifter.Infrastructure.Repositories.Interfaces.IUserCommand users,
        CancellationToken ct)
    {
        if (request.rest_hours is < 1 or > 24)
            throw new Shifter.Application.Common.Exceptions.ValidationException(
                "Rest must be between 1 and 24 hours.");

        await users.SetRestHoursAsync(CurrentUserId(), request.rest_hours, ct);

        return Ok(new RestDto(request.rest_hours));
    }

    /// <summary>The caller's id, straight from the token.</summary>
    private int CurrentUserId()
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int id))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return id;
    }

    /// <summary>Returns the identity carried by the bearer token.</summary>
    [HttpGet]
    [Route("me")]
    public ActionResult<MeDto> Me()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var login = User.FindFirstValue(ClaimTypes.Name);

        if (!int.TryParse(id, out var userId) || string.IsNullOrWhiteSpace(login))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return Ok(new MeDto(userId, login));
    }

    public record MeDto(int id, string login);
}

public record ForgotBody(string? email);

public record ResetBody(string? token, string? password);
