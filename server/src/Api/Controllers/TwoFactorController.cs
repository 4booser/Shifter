using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Auth.Services;

namespace Shifter.Api.Controllers;

// Authenticated by default: anything added here is protected unless it opts out
// with [AllowAnonymous], so a new endpoint cannot be left open by forgetting an
// attribute.
/// <summary>Turning the second factor on and off for the signed-in account.</summary>
[Authorize]
[Route("shifter/v1/auth")]
[Tags(ApiTags.Auth)]
public class TwoFactorController : ControllerBase
{
    public record CodeBody(string code);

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
}
