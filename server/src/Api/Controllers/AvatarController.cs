
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;
using Shifter.Application.Features.Account.Services;

namespace Shifter.Api.Controllers;

/// <summary>The face on the profile.</summary>
[Authorize]
[Route("shifter/v1/account/avatar")]
public class AvatarController : ControllerBase
{
    private readonly AccountProfile _profile;

    public AvatarController(AccountProfile profile) => _profile = profile;

    [HttpPut]
    public async Task<IActionResult> Set([FromBody] AvatarDto request, CancellationToken ct)
    {
        var avatar = await _profile.SetAvatarAsync(User.UserId(), request.kind, request.data, ct);

        return Ok(new { kind = avatar.Kind, data = avatar.Data });
    }

    /// <summary>The recovery address.</summary>
    [HttpPut("email")]
    [EnableRateLimiting(HardeningExtensions.EmailPolicy)]
    public async Task<IActionResult> Email([FromBody] EmailDto request, CancellationToken ct)
        => Ok(new { email = await _profile.SetEmailAsync(User.UserId(), request.email, ct) });

    /// <summary>The month's letter, on or off.</summary>
    [HttpPut("letter")]
    public async Task<IActionResult> Letter([FromBody] LetterDto request, CancellationToken ct)
        => Ok(new { on = await _profile.SetLetterAsync(User.UserId(), request.on, ct) });

    /// <summary>This account's invite link, minted on first ask, plus how many people have arrived through it.</summary>
    [HttpGet("/shifter/v1/account/referral")]
    public async Task<IActionResult> Referral(CancellationToken ct)
    {
        var referral = await _profile.ReferralAsync(User.UserId(), ct);

        return Ok(new { code = referral.Code, invited = referral.Invited });
    }

    [HttpPut("contacts")]
    public async Task<IActionResult> Contacts([FromBody] ContactsDto request, CancellationToken ct)
    {
        var contacts = await _profile.SetContactsAsync(User.UserId(), request.phone, request.telegram, ct);

        return Ok(new { phone = contacts.Phone, telegram = contacts.Telegram });
    }
}

public record AvatarDto(string? kind, string? data);
public record ContactsDto(string? phone, string? telegram);
public record EmailDto(string? email);

public record LetterDto(bool on);
