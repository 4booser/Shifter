using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Auth.Services;

namespace Shifter.Api.Controllers;

// Authenticated by default: anything added here is protected unless it opts out
// with [AllowAnonymous], so a new endpoint cannot be left open by forgetting an
// attribute.
/// <summary>A lost password: the letter with the link, and the new password the link sets.</summary>
[Authorize]
[Route("shifter/v1/auth")]
[Tags(ApiTags.Auth)]
public class PasswordResetController : ControllerBase
{
    private readonly PasswordResetService _resets;
    private readonly IWebHostEnvironment _environment;

    public PasswordResetController(PasswordResetService resets, IWebHostEnvironment environment)
    {
        _resets = resets;
        _environment = environment;
    }

    /// <summary>Always 202, known address or not: an endpoint that says "no such account" is an endpoint that enumerates…</summary>
    [HttpPost]
    [AllowAnonymous]
    [Route("password/forgot")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    [ProducesResponseType(typeof(ForgotAnswerDto), StatusCodes.Status202Accepted)]
    [AlsoAnswers(typeof(DevResetTokenDto))]
    public async Task<ActionResult<ForgotAnswerDto>> Forgot([FromBody] ForgotBody request, CancellationToken ct)
    {
        var token = await _resets.RequestAsync(request.email, _environment.IsDevelopment(), ct);

        return token is null ? Accepted(new ForgotAnswerDto()) : Accepted(new DevResetTokenDto(token));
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
}

public record ForgotBody(string? email);

public record ResetBody(string? token, string? password);

/// <summary>The answer to a lost password: nothing, whether or not the address has an account.</summary>
public record ForgotAnswerDto;

/// <summary>The same answer in development, carrying the reset token so the flow can be tried without a mailbox.</summary>
public record DevResetTokenDto(string dev_token);
