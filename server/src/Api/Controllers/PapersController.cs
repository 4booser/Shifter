
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Features.Papers;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>The papers: the income statement, the accountant's CSV, the chronicle.</summary>
[Authorize]
[Route("shifter/v1/papers")]
public class PapersController : ControllerBase
{
    private readonly PapersService _papers;
    private readonly ChronicleService _chronicle;

    public PapersController(PapersService papers, ChronicleService chronicle)
    {
        _papers = papers;
        _chronicle = chronicle;
    }

    /// <summary>The private chronicle — the reader's own eyes only, by construction.</summary>
    [HttpGet("chronicle")]
    public async Task<ActionResult<ChronicleChapterDto[]>> Chronicle(CancellationToken ct)
        => Ok((await _chronicle.ReadAsync(User.UserId(), ct)).Select(chapter => new ChronicleChapterDto(
            chapter.LocationId,
            chapter.Name,
            chapter.FirstDay,
            chapter.LastDay,
            chapter.DaysWorked,
            chapter.Hours,
            chapter.Earned,
            chapter.RateFirst,
            chapter.RateLast,
            chapter.Current,
            chapter.PrivateNote,
            chapter.Currency)));

    public record NoteDto(string? note);

    [HttpPut("chronicle/{locationId:int}/note")]
    public async Task<IActionResult> Note(
        int locationId, [FromBody] NoteDto request, CancellationToken ct)
    {
        await _chronicle.NoteAsync(User.UserId(), locationId, request.note, ct);

        return NoContent();
    }

    [HttpGet("income.pdf")]
    public async Task<IActionResult> Income(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        [FromQuery] string? lang,
        CancellationToken ct)
    {
        var pdf = await _papers.IncomeStatementAsync(
            User.UserId(), from, to, Shifter.Application.Common.Text.Say.Known(lang), ct);

        return File(pdf, "application/pdf", $"shifter-income-{from:yyyy-MM}-{to:yyyy-MM}.pdf");
    }

    [HttpGet("accountant.csv")]
    public async Task<IActionResult> Accountant(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        [FromQuery] string? lang,
        CancellationToken ct)
    {
        var csv = await _papers.AccountantCsvAsync(
            User.UserId(), from, to, Shifter.Application.Common.Text.Say.Known(lang), ct);

        return File(
            System.Text.Encoding.UTF8.GetBytes(csv),
            "text/csv; charset=utf-8",
            $"shifter-accountant-{from:yyyy-MM}-{to:yyyy-MM}.csv");
    }
}

/// <summary>One place in the chronicle: when the work there began and ended, what it came to, and the reader's own note on it.</summary>
public record ChronicleChapterDto(
    int location_id,
    string name,
    string? first_day,
    string? last_day,
    int days,
    double hours,
    decimal earned,
    /// <summary>The hourly rate on the first and last worked placements that had one.</summary>
    decimal? rate_first,
    decimal? rate_last,
    bool current,
    string? note,
    /// <summary>The place's own money. Empty is the app's own currency.</summary>
    string currency);
