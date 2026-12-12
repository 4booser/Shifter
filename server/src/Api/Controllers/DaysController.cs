using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>The calendar's days, one or many at a time, and the figures read off them.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class DaysController : ControllerBase
{
    private readonly IDayHandler _dayHandler;

    public DaysController(IDayHandler dayHandler) => _dayHandler = dayHandler;

    [HttpGet]
    [Route("days")]
    public async Task<ActionResult<DaysDto>> GetDays(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        [FromQuery(Name = "base")] string? @base,
        CancellationToken ct)
        // base is the currency to restate the range in. Absent means the
        // client does not want a conversion, which is the common case.
        => Ok(await _dayHandler.ListAsync(User.UserId(), from, to, ct, @base));

    /// <summary>Each month of the range with the totals the calendar shows for it, and the days in brief: one read where
    /// statistics used to make one a month.</summary>
    [HttpGet]
    [Route("days/monthly")]
    public async Task<ActionResult<MonthlyDto>> GetMonthly(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
        => Ok(await _dayHandler.MonthlyAsync(User.UserId(), from, to, ct));

    /// <summary>The figures the badges are measured against, counted over all of time.</summary>
    [HttpGet]
    [Route("badges")]
    public async Task<ActionResult<BadgeFiguresDto>> GetBadges(CancellationToken ct)
        => Ok(await _dayHandler.BadgesAsync(User.UserId(), ct));

    /// <summary>Applies one template across many dates at once, for dragging over the calendar and for generating a rota.</summary>
    [HttpPost]
    [Route("days/bulk")]
    public async Task<ActionResult<StruckDayDto[]>> BulkDays(
        [FromBody] BulkShiftDto request,
        CancellationToken ct)
        => Ok(await _dayHandler.BulkAsync(request, User.UserId(), ct));

    /// <summary>Colours many days at once, each with its own value — a whole month, a week, or a pattern that alternates, in…</summary>
    [HttpPost]
    [Route("days/colour")]
    public async Task<ActionResult<DayDto[]>> ColourDays(
        [FromBody] BulkColourDto request,
        CancellationToken ct)
        => Ok(await _dayHandler.ColourAsync(request, User.UserId(), ct));

    /// <summary>Upsert: the date in the route identifies the day, and the body carries its full contents, so repeating the…</summary>
    [HttpPut]
    [Route("days/{date}")]
    public async Task<ActionResult<DayDto>> SaveDay(
        DateOnly date,
        [FromBody] DaySaveDto request,
        CancellationToken ct)
        => Ok(await _dayHandler.SaveAsync(request, User.UserId(), date, ct));
}
