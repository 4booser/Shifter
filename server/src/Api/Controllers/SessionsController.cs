using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Exceptions;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>The devices holding a key to this account: every live refresh token, wearing the browser label it signed in…</summary>
[Authorize]
[Route("shifter/v1/account/sessions")]
public class SessionsController : ControllerBase
{
    private readonly ShifterDbContext _tokens;
    private readonly ITokenCommand _command;

    public SessionsController(ShifterDbContext tokens, ITokenCommand command)
    {
        _tokens = tokens;
        _command = command;
    }

    [HttpGet]
    public async Task<ActionResult> List(CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        var rows = await _tokens.Tokens
            .AsNoTracking()
            .Where(token => token.UserId == User.UserId() && token.RevokedAt == null && token.ExpiresAt > now)
            .OrderByDescending(token => token.CreatedAt)
            .Select(token => new
            {
                id = token.Id,
                created_at = token.CreatedAt,
                expires_at = token.ExpiresAt,
                user_agent = token.UserAgent,
            })
            .ToArrayAsync(ct);

        return Ok(new { sessions = rows });
    }

    [HttpDelete("{id:int}")]
    public async Task<ActionResult> Revoke(int id, CancellationToken ct)
    {
        var sessionId = await _tokens.Tokens
            .Where(entry => entry.Id == id && entry.UserId == User.UserId())
            .Select(entry => (Guid?)entry.SessionId)
            .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Session does not exist.");

        // The whole sign-in, not the one row: the device may have renewed
        // since the list was read, and the row the list showed is then
        // already spent while its successor carries on. Its access tokens
        // stop with it.
        await _command.RevokeSessionAsync(User.UserId(), sessionId, ct);

        return NoContent();
    }
}
