using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Account.DTOs;
using Shifter.Application.Features.Account.Services;

namespace Shifter.Api.Controllers;

/// <summary>The account itself, as opposed to signing in and out.</summary>
[Authorize]
[Route("shifter/v1/account")]
public class AccountController : Controller
{
    private readonly AccountService _account;

    public AccountController(AccountService account) => _account = account;

    [HttpGet]
    public async Task<ActionResult<ProfileDto>> Get(CancellationToken ct)
        => Ok(await _account.GetAsync(new GetProfileDto(User.UserId()), ct));

    [HttpPut]
    public async Task<ActionResult<ProfileDto>> Update(
        [FromBody] UpdateProfileBody request,
        CancellationToken ct)
        => Ok(await _account.UpdateAsync(
            new UpdateProfileDto(User.UserId(), request.first_name, request.last_name), ct));

    // The stricter limit is on what asks for a password or changes how the
    // account is entered. Reading the profile is what every page does on
    // arrival and answers to the general one.
    [HttpPut]
    [Route("password")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult<ProfileDto>> ChangePassword(
        [FromBody] ChangePasswordBody request,
        CancellationToken ct)
        => Ok(await _account.ChangePasswordAsync(
            new ChangePasswordDto(
                User.UserId(),
                request.current_password,
                request.new_password,
                Shifter.Application.Features.Auth.Services.AuthTokenIssuer.SessionOf(User)),
            ct));

    /// <summary>Attaches a Google account to this one.</summary>
    [HttpPost]
    [Route("google")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult<ProfileDto>> LinkGoogle(
        [FromBody] LinkGoogleBody request,
        CancellationToken ct)
        => Ok(await _account.LinkGoogleAsync(new LinkGoogleDto(User.UserId(), request.credential), ct));

    [HttpDelete]
    [Route("google")]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<ActionResult<ProfileDto>> UnlinkGoogle(CancellationToken ct)
        => Ok(await _account.UnlinkGoogleAsync(new UnlinkGoogleDto(User.UserId()), ct));

    /// <summary>What the public card shows, and whether there is one at all.</summary>
    [HttpGet]
    [Route("card")]
    public async Task<ActionResult<CardSettingsDto>> GetCard(CancellationToken ct)
        => Ok(await _account.CardAsync(User.UserId(), ct));

    /// <summary>Switches the card on or off and decides what it shows.</summary>
    [HttpPut]
    [Route("card")]
    public async Task<ActionResult<CardSettingsDto>> SetCard(
        [FromBody] CardSettingsDto request,
        CancellationToken ct)
        => Ok(await _account.SetCardAsync(User.UserId(), request, ct));

    [HttpDelete]
    [EnableRateLimiting(HardeningExtensions.AuthPolicy)]
    public async Task<IActionResult> Delete(
        [FromBody] DeleteAccountBody request,
        CancellationToken ct)
    {
        await _account.DeleteAsync(
            new DeleteAccountDto(User.UserId(), request.password, request.confirm_login), ct);

        return NoContent();
    }
}
