using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Business.Services;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>A day's history: every write that touched it, newest first.</summary>
[Authorize]
[Route("shifter/v1/days")]
public class HistoryController : ControllerBase
{
    private readonly DayHistory _history;

    public HistoryController(DayHistory history) => _history = history;

    [HttpGet("{date}/history")]
    public async Task<ActionResult<DayHistoryDto>> History(string date, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out var day))
            throw new ValidationException("The date looks wrong.", ErrorCodes.DateFormat);

        return Ok(await _history.OfAsync(User.UserId(), day, ct));
    }
}
