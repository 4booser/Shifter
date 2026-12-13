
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
    public async Task<ActionResult<AvatarDto>> Set([FromBody] AvatarDto request, CancellationToken ct)
    {
        var avatar = await _profile.SetAvatarAsync(User.UserId(), request.kind, request.data, ct);

        return Ok(new AvatarDto(avatar.Kind, avatar.Data));
    }

    /// <summary>The recovery address.</summary>
    [HttpPut("email")]
    [EnableRateLimiting(HardeningExtensions.EmailPolicy)]
    public async Task<ActionResult<EmailDto>> Email([FromBody] EmailDto request, CancellationToken ct)
        => Ok(new EmailDto(await _profile.SetEmailAsync(User.UserId(), request.email, ct)));

    /// <summary>The month's letter, on or off.</summary>
    [HttpPut("letter")]
    public async Task<ActionResult<LetterDto>> Letter([FromBody] LetterDto request, CancellationToken ct)
        => Ok(new LetterDto(await _profile.SetLetterAsync(User.UserId(), request.on, ct)));

    /// <summary>This account's invite link, minted on first ask, plus how many people have arrived through it.</summary>
    [HttpGet("/shifter/v1/account/referral")]
    public async Task<ActionResult<ReferralDto>> Referral(CancellationToken ct)
    {
        var referral = await _profile.ReferralAsync(User.UserId(), ct);

        return Ok(new ReferralDto(referral.Code, referral.Invited));
    }

    [HttpPut("contacts")]
    public async Task<ActionResult<ContactsDto>> Contacts([FromBody] ContactsDto request, CancellationToken ct)
    {
        var contacts = await _profile.SetContactsAsync(User.UserId(), request.phone, request.telegram, ct);

        return Ok(new ContactsDto(contacts.Phone, contacts.Telegram));
    }
}

public record AvatarDto(string? kind, string? data);
public record ContactsDto(string? phone, string? telegram);
public record EmailDto(string? email);

public record LetterDto(bool on);

/// <summary>This account's invite code and how many people have signed up through it.</summary>
public record ReferralDto(string? code, int invited);
