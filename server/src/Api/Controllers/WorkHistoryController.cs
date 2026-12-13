using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Repositories;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Domain.Entities;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>A biography made of shifts.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class WorkHistoryController : ControllerBase
{
    private readonly IShifterQuery _query;
    private readonly UserToday _today;

    public WorkHistoryController(
        IShifterQuery query,
        UserToday today)
    {
        _query = query;
        _today = today;
    }

    /// <summary>A biography made of shifts: how long, where, how many, what an hour was worth.</summary>
    [HttpGet]
    [Route("history")]
    public async Task<ActionResult<WorkHistoryDto>> WorkHistory(
        [FromQuery] bool money,
        CancellationToken ct)
    {
        DateOnly today = await TodayAsync(ct);

        Day[] days = await _query.GetDaysInRangeAsync(
            User.UserId(), new DateOnly(2000, 1, 1), today, ct);

        Location[] places = await _query.GetLocationsAsync(User.UserId(), true, ct);

        return Ok(Application.Features.Business.Services.WorkHistory.Of(
            days, places.ToDictionary(place => place.Id), today, money));
    }

    /// <summary>The day where the person asking is, rather than in UTC or in Kyiv.</summary>
    private Task<DateOnly> TodayAsync(CancellationToken ct) => _today.OfAsync(User.UserId(), ct);
}
