using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Papers;

namespace Shifter.Api.Controllers;

/// <summary>"Download everything": the route every client already knows, serving the takeout archive.</summary>
[Authorize]
[Route("shifter/v1/account/export")]
[EnableRateLimiting(HardeningExtensions.AuthPolicy)]
public class ExportController : ControllerBase
{
    private readonly TakeoutService _takeout;

    public ExportController(TakeoutService takeout) => _takeout = takeout;

    [HttpGet]
    public async Task<IActionResult> Everything([FromServices] Shifter.Application.Common.Time.UserToday today, CancellationToken ct)
        => File(
            await _takeout.BuildAsync(UserId(), ct),
            "application/zip",
            $"shifter-export-{await today.OfAsync(UserId(), ct):yyyy-MM-dd}.zip");

    private int UserId()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(id, out var userId))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return userId;
    }
}
