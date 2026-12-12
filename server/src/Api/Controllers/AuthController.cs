using System.Security.Claims;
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
    private readonly SignInService _signIn;
    private readonly SessionService _sessions;
    private readonly Shifter.Application.Features.Auth.Services.PasswordResetService _resets;
    private readonly IWebHostEnvironment _environment;

    public AuthController(
        SignInService signIn,
        SessionService sessions,
        Shifter.Application.Features.Auth.Services.PasswordResetService resets,
        IWebHostEnvironment environment)
    {
        _signIn = signIn;
        _sessions = sessions;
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
        var result = await _signIn.RegisterAsync(request, ct);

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
            return Ok(await _signIn.LoginAsync(request, ct));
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
        var (secret, url) = await twoFactor.BeginAsync(User.UserId(), ct);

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
        => Ok(new BackupCodesDto(await twoFactor.EnableAsync(User.UserId(), request.code.Trim(), ct)));

    [HttpPost]
    [Microsoft.AspNetCore.Authorization.Authorize]
    [Route("2fa/disable")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult> TwoFactorDisable(
        [FromBody] CodeBody request,
        [FromServices] TwoFactorService twoFactor,
        CancellationToken ct)
    {
        await twoFactor.DisableAsync(User.UserId(), request.code.Trim(), ct);

        return NoContent();
    }

    /// <summary>Trades a refresh token for a new pair.</summary>
    [HttpPost]
    [AllowAnonymous]
    [Route("refresh")]
    public async Task<ActionResult<AuthResponseDto>> Refresh(
        [FromBody] RefreshDto request,
        CancellationToken ct)
    {
        var result = await _sessions.RefreshAsync(request, ct);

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
        var result = await _signIn.GoogleAsync(request, ct);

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
        var result = await _sessions.LogoutAsync(request, ct);

        return Ok(result);
    }

    /// <summary>Ends every session on every device. Requires a live token.</summary>
    [HttpPost]
    [Route("logout/all")]
    public async Task<ActionResult<LogoutResultDto>> LogoutEverywhere(CancellationToken ct)
    {
        var result = await _sessions.LogoutEverywhereAsync(new LogoutEverywhereDto(User.UserId()), ct);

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
                "Goal cannot be negative.");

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
                "The share must be between 0 and 100 percent.");

        if (request.goal < 0)
            throw new Shifter.Application.Common.Exceptions.ValidationException(
                "A goal cannot be negative.");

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
                "Rest must be between 1 and 24 hours.");

        await users.SetRestHoursAsync(User.UserId(), request.rest_hours, ct);

        return Ok(new RestDto(request.rest_hours));
    }

    /// <summary>Returns the identity carried by the bearer token.</summary>
    [HttpGet]
    [Route("me")]
    public ActionResult<MeDto> Me()
    {
        var userId = User.FindUserId();
        var login = User.FindFirstValue(ClaimTypes.Name);

        if (userId is null || string.IsNullOrWhiteSpace(login))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return Ok(new MeDto(userId.Value, login));
    }

    public record MeDto(int id, string login);
}

public record ForgotBody(string? email);

public record ResetBody(string? token, string? password);
