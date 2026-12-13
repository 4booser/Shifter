using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Features.Account.Services;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>The devices holding a key to this account: every live refresh token, wearing the browser label it signed in…</summary>
[Authorize]
[Route("shifter/v1/account/sessions")]
public class SessionsController : ControllerBase
{
    private readonly AccountSessions _sessions;

    public SessionsController(AccountSessions sessions) => _sessions = sessions;

    [HttpGet]
    public async Task<ActionResult<SessionsDto>> List(CancellationToken ct)
        => Ok(new SessionsDto(await _sessions.ListAsync(User.UserId(), ct)));

    [HttpDelete("{id:int}")]
    public async Task<ActionResult> Revoke(int id, CancellationToken ct)
    {
        await _sessions.RevokeAsync(User.UserId(), id, ct);

        return NoContent();
    }
}

/// <summary>Every device holding a key to this account.</summary>
public record SessionsDto(AccountSession[] sessions);
