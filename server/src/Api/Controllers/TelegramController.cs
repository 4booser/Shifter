using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Telegram;

namespace Shifter.Api.Controllers;

/// <summary>The account side of the bot: link codes, status, unlink.</summary>
[Authorize]
[Route("shifter/v1/telegram")]
public class TelegramController : ControllerBase
{
    private readonly TelegramAccess _access;
    private readonly TelegramOptions _options;
    private readonly TelegramLinkCodes _codes;

    public TelegramController(TelegramAccess access, IOptions<TelegramOptions> options, TelegramLinkCodes codes)
    {
        _access = access;
        _options = options.Value;
        _codes = codes;
    }

    [HttpGet]
    public async Task<ActionResult<TelegramStatusDto>> Status(CancellationToken ct)
    {
        if (!_options.Enabled) return NotFound();

        var link = await _access.LinkOfAsync(User.UserId(), ct);

        // Which chat and since when, so the owner can tell their own chat
        // from one they never bound.
        return Ok(new TelegramStatusDto(
            link is not null,
            _options.BotName,
            link?.ChatName,
            link is null ? null : DateTime.SpecifyKind(link.LinkedAt, DateTimeKind.Utc)));
    }

    /// <summary>A code to type to the bot, and a longer one for the bot link; the account's earlier pair stops working. The page says which language it reads, and the bot answers the chat it binds in that one.</summary>
    [HttpPost("link-code")]
    [EnableRateLimiting(HardeningExtensions.TelegramPolicy)]
    public async Task<ActionResult<TelegramLinkCodeDto>> LinkCode([FromBody] LinkCodeRequest? request = null, CancellationToken ct = default)
    {
        if (!_options.Enabled) return NotFound();

        var issued = await _codes.IssueAsync(User.UserId(), request?.language, ct);

        return Ok(new TelegramLinkCodeDto(issued.Code, issued.Start, _options.BotName));
    }

    [HttpDelete]
    public async Task<ActionResult> Unlink(CancellationToken ct)
    {
        await _access.UnlinkAsync(User.UserId(), ct);

        return NoContent();
    }
}

/// <summary>What the account page sends with a request for a link code.</summary>
public sealed record LinkCodeRequest(string? language = null);

/// <summary>Whether the account is linked to the bot, and to which chat since when.</summary>
public record TelegramStatusDto(bool linked, string bot, string? chat, DateTime? linked_at);

/// <summary>A code to type to the bot, a longer one for the bot link, and the bot's name.</summary>
public record TelegramLinkCodeDto(string code, string start, string bot);
