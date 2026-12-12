using System.Security.Claims;

using Shifter.Application.Common.Exceptions;

namespace Shifter.Api.Extensions;

/// <summary>Who is calling, read off the token in one place for every controller, the limiter and the session check.</summary>
public static class ClaimsPrincipalExtensions
{
    /// <summary>The account's id, or nothing where the token carries none a number can be read from.</summary>
    public static int? FindUserId(this ClaimsPrincipal principal)
        => int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out int id) ? id : null;

    /// <summary>The account's id. A signed-in request without one is refused as unauthorised rather than read as somebody.</summary>
    public static int UserId(this ClaimsPrincipal principal)
        => principal.FindUserId()
            ?? throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);
}
