using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Text;
using Shifter.Application.Features.Assistant;

namespace Shifter.Api.Controllers;

/// <summary>The assistant: a thread you can ask about your own months, the blanks it would like filled, and a written-out…</summary>
[Authorize]
[Route("shifter/v1/assistant")]
public class AssistantController : ControllerBase
{
    private readonly AssistantService _assistant;

    public AssistantController(AssistantService assistant) => _assistant = assistant;

    /// <summary>The case for a raise at one place, assembled out of the person's own record: how long the rate has stood…</summary>
    [HttpGet("raise")]
    public async Task<ActionResult<RaiseCaseDto[]>> Raise(
        [FromServices] RaiseCaseService raises,
        [FromQuery] string? lang,
        CancellationToken ct)
        => Ok(await raises.ForAsync(User.UserId(), lang, ct));

    [HttpGet("messages")]
    public async Task<ActionResult<AssistantMessageDto[]>> Messages(CancellationToken ct)
        => Ok((await _assistant.ThreadAsync(User.UserId(), ct)).Select(Shape));

    [HttpPost("ask")]
    [EnableRateLimiting(HardeningExtensions.AssistantPolicy)]
    public async Task<ActionResult<AssistantMessageDto>> Ask(
        [FromBody] AskDto request, [FromServices] Shifter.Application.Common.Time.UserToday userToday, CancellationToken ct)
    {
        // The client sends its own dates: a month is a local idea, and asking
        // about "this month" in UTC is asking about the wrong one twice a year.
        var today = request.today ?? await userToday.OfAsync(User.UserId(), ct);
        var from = request.from ?? new DateOnly(today.Year, today.Month, 1);
        var to = request.to ?? today;

        return Ok(Shape(await _assistant.AskAsync(
            User.UserId(),
            request.text ?? "",
            from,
            to,
            today,
            ct,
            request.money?.ToStyle(request.lang) ?? MoneyStyle.Default.In(request.lang),
            request.lang)));
    }

    [HttpDelete("messages")]
    public async Task<IActionResult> Clear(CancellationToken ct)
    {
        await _assistant.ClearAsync(User.UserId(), ct);

        return NoContent();
    }

    [HttpGet("report")]
    [EnableRateLimiting(HardeningExtensions.AssistantPolicy)]
    public async Task<ActionResult<AssistantReportDto>> Report(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] MoneyQuery money, [FromQuery] string? lang, CancellationToken ct)
        => Ok(await _assistant.ReportAsync(User.UserId(), from, to, ct, money.ToStyle(lang), lang));

    [HttpGet("gaps")]
    public async Task<ActionResult<AssistantGaps.Gap[]>> Gaps(
        [FromQuery] DateOnly? today, [FromQuery] string? lang, [FromServices] Shifter.Application.Common.Time.UserToday userToday, CancellationToken ct)
        => Ok(await _assistant.GapsAsync(
            User.UserId(), today ?? await userToday.OfAsync(User.UserId(), ct), ct, lang));

    [HttpPost("gaps")]
    public async Task<IActionResult> AnswerGap([FromBody] GapAnswerDto request, CancellationToken ct)
    {
        if (request.kind is not ("tips" or "revenue" or "pool"))
            throw new ValidationException("Такой вопрос мы не задавали.", ErrorCodes.AssistantQuestionUnknown);

        await _assistant.AnswerGapAsync(
            User.UserId(), request.kind, request.date, request.shift_id, request.value, ct);

        return NoContent();
    }

    private static AssistantMessageDto Shape(Shifter.Domain.Entities.AssistantMessage message) => new(
        message.Id,
        message.Role,
        message.Text,
        message.Source,
        message.CreatedAt);
}

/// <param name="lang">The page's language: the answer is written in it where the app writes it (Russian or Ukrainian; anything else gets Russian), and its sums take the page's comma and spaces.</param>
public record AskDto(string? text, DateOnly? from, DateOnly? to, DateOnly? today, MoneyQuery? money = null, string? lang = null);

public record GapAnswerDto(string kind, DateOnly date, int? shift_id, decimal value);

/// <summary>One turn of the conversation with the assistant, the person's or its own.</summary>
public record AssistantMessageDto(
    int id,
    /// <summary>"user" or "assistant".</summary>
    string role,
    string text,
    /// <summary>"model" or "local" on an answer, null on a person's own message.</summary>
    string? source,
    DateTime created_at);
