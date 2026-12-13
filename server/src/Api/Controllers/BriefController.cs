
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Brief;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>The daily brief, computed by us and worded once a day.</summary>
[Authorize]
[Route("shifter/v1/brief")]
public class BriefController : ControllerBase
{
    private readonly BriefService _briefs;

    public BriefController(BriefService briefs) => _briefs = briefs;

    // No limit of its own on the route. A calendar asks for this on every
    // visit and after every edit, and nearly always gets back what was already
    // written; what costs money is the model writing it afresh, and that is
    // counted where the model is called, one account's hour at a time. Past
    // the count the words are our own, which is a brief all the same.
    [HttpGet("today")]
    public async Task<ActionResult<BriefTodayDto>> Today(
        [FromQuery] DateOnly? date,
        [FromQuery] string? lang,
        [FromQuery] MoneyQuery money,
        [FromServices] Shifter.Application.Common.Time.UserToday userToday,
        [FromServices] Shifter.Application.Common.Time.AppClock clock,
        CancellationToken ct)
    {
        // The client sends its own local date: a brief about "today" written
        // in UTC is about yesterday for half the planet. One that sends none
        // gets the date where they said they are.
        var ours = DateOnly.FromDateTime(clock.UtcNow);
        var today = date ?? await userToday.OfAsync(User.UserId(), ct);

        // Nobody's today is further than a day from ours, whatever their time
        // zone. A date beyond that is a clock set wrong or a question about
        // some other day, and it is answered in our own words: the paragraph
        // a model writes is kept per day, and a day nobody is living in is
        // not one to pay for.
        var (brief, wording) = Math.Abs(today.DayNumber - ours.DayNumber) <= 1
            ? await _briefs.ForTodayAsync(User.UserId(), today, ct, lang, money.ToStyle(lang))
            : new TodaysBrief(await _briefs.InOurWordsAsync(User.UserId(), today, ct, lang, money.ToStyle(lang)), false);

        return Ok(new BriefTodayDto(
            brief.Date.ToString("yyyy-MM-dd"),
            brief.Headline,
            brief.Body,
            brief.Tip,
            brief.Mood,
            brief.Source,
            brief.CreatedAt,
            wording));
    }

    /// <summary>The day page under the calendar: today, the month, what the figures noticed, and what is coming.</summary>
    /// <remarks>
    /// With <c>with=facts</c> the answer is <c>{ blocks, facts }</c>: the chart beside the blocks draws the facts,
    /// and asking for them apart read the whole month a second time. Without it, the blocks alone as they always
    /// were, for the builds that ask for the facts on their own.
    /// </remarks>
    [HttpGet("blocks")]
    [AlsoAnswers(typeof(BriefPageDto))]
    public async Task<ActionResult<BriefBlockDto[]>> Blocks(
        [FromQuery] DateOnly? date,
        [FromQuery] string? lang,
        [FromQuery] MoneyQuery money,
        [FromQuery] string? with,
        [FromServices] Shifter.Application.Common.Time.UserToday userToday,
        CancellationToken ct)
    {
        var page = await _briefs.PageAsync(
            User.UserId(), date ?? await userToday.OfAsync(User.UserId(), ct), ct, lang, money.ToStyle(lang));

        return string.Equals(with, "facts", StringComparison.OrdinalIgnoreCase)
            ? Ok(new BriefPageDto(page.Blocks, page.Facts))
            : Ok(page.Blocks);
    }

    /// <summary>The facts the brief was written from — the "show your work" button.</summary>
    [HttpGet("facts")]
    public async Task<ActionResult<BriefFacts>> Facts(
        [FromQuery] DateOnly? date, [FromServices] Shifter.Application.Common.Time.UserToday userToday, CancellationToken ct)
        => Ok(await _briefs.GatherAsync(User.UserId(), date ?? await userToday.OfAsync(User.UserId(), ct), ct));
}

/// <summary>The day's brief: a headline, a paragraph and a tip, and where the words came from.</summary>
public record BriefTodayDto(
    /// <summary>"yyyy-MM-dd".</summary>
    string date,
    string headline,
    string body,
    string? tip,
    string? mood,
    /// <summary>"model" or "local".</summary>
    string source,
    /// <summary>When these words were put in the table: the same moment on every visit while they stand, a new one once they are written again. A language switch and back reads the first language's own words rather than writing them a second time, and this says so.</summary>
    DateTime written_at,
    /// <summary>Whether this account's figures go to the outside model to be worded. Words of our own beside it are ours only until the model's are in, and saying "nothing was sent" under them would not be true.</summary>
    bool model_wording);

/// <summary>The day page's blocks together with the facts the chart beside them draws, answered with <c>with=facts</c>.</summary>
public record BriefPageDto(BriefBlockDto[] blocks, BriefFacts facts);
