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
//
// Signing in is served by a controller per part of it, all under the one route
// and the Auth tag the clients' types are generated under: signing in and out
// here, a lost password, the second factor and the settings apart.
/// <summary>Signing up, in and out, and renewing a session.</summary>
[Authorize]
[Route("shifter/v1/auth")]
[Tags(ApiTags.Auth)]
public class AuthController : Controller
{
    // The stricter limit sits on each action where a password or a code is
    // tried, and on nothing else here. Renewing a session presents a long
    // random token nobody can guess, every open tab does it every quarter of
    // an hour, and unsigned it is counted by address: a bar's whole crew
    // behind one router would share ten a minute between them, and the one
    // refused would be signed out for it.
    private readonly SignInService _signIn;
    private readonly SessionService _sessions;

    public AuthController(SignInService signIn, SessionService sessions)
    {
        _signIn = signIn;
        _sessions = sessions;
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
    [AlsoAnswers(typeof(TwoFactorChallengeDto))]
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
