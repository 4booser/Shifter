using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Telegram;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Api.Controllers;

/// <summary>The account side of the bot: link codes, status, unlink.</summary>
[Authorize]
[Route("shifter/v1/telegram")]
public class TelegramController : ControllerBase
{
    private readonly ShifterDbContext _db;
    private readonly TelegramOptions _options;
    private readonly TelegramLinkCodes _codes;

    public TelegramController(ShifterDbContext db, IOptions<TelegramOptions> options, TelegramLinkCodes codes)
    {
        _db = db;
        _options = options.Value;
        _codes = codes;
    }

    [HttpGet]
    public async Task<ActionResult> Status(CancellationToken ct)
    {
        if (!_options.Enabled) return NotFound();

        var link = await _db.TelegramLinks
            .AsNoTracking()
            .Where(row => row.UserId == UserId())
            .Select(row => new { row.ChatName, row.LinkedAt })
            .FirstOrDefaultAsync(ct);

        // Which chat and since when, so the owner can tell their own chat
        // from one they never bound.
        return Ok(new
        {
            linked = link is not null,
            bot = _options.BotName,
            chat = link?.ChatName,
            linked_at = link is null ? (DateTime?)null : DateTime.SpecifyKind(link.LinkedAt, DateTimeKind.Utc),
        });
    }

    /// <summary>A code to type to the bot, and a longer one for the bot link; the account's earlier pair stops working. The page says which language it reads, and the bot answers the chat it binds in that one.</summary>
    [HttpPost("link-code")]
    [EnableRateLimiting(HardeningExtensions.TelegramPolicy)]
    public ActionResult LinkCode([FromBody] LinkCodeRequest? request = null)
    {
        if (!_options.Enabled) return NotFound();

        var issued = _codes.Issue(UserId(), request?.language);

        return Ok(new { code = issued.Code, start = issued.Start, bot = _options.BotName });
    }

    [HttpDelete]
    public async Task<ActionResult> Unlink(CancellationToken ct)
    {
        await _db.TelegramLinks
            .Where(link => link.UserId == UserId())
            .ExecuteDeleteAsync(ct);

        return NoContent();
    }

    private int UserId()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(id, out var userId))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return userId;
    }
}

/// <summary>What the account page sends with a request for a link code.</summary>
public sealed record LinkCodeRequest(string? language = null);
