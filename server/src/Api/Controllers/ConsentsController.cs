using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Brief;
using Shifter.Application.Features.Import;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Api.Controllers;

/// <summary>
/// What this account has agreed may leave for an outside service: the month's
/// figures and the questions asked, to the model that words the brief and the
/// assistant, and a photographed rota or receipt, to the service that reads
/// it. Each is off until its owner switches it on, and each can be taken back.
/// </summary>
[Authorize]
[Route("shifter/v1/account/consents")]
public class ConsentsController : ControllerBase
{
    private readonly ShifterDbContext _db;
    private readonly GeminiBriefClient _model;
    private readonly PhotoImportService _reader;

    public ConsentsController(ShifterDbContext db, GeminiBriefClient model, PhotoImportService reader)
    {
        _db = db;
        _model = model;
        _reader = reader;
    }

    [HttpGet]
    public async Task<ActionResult<ConsentsDto>> Get(CancellationToken ct)
    {
        var id = UserId();

        var consents = await _db.Users
            .AsNoTracking()
            .Where(user => user.Id == id)
            .Select(user => new { user.ModelWording, user.PhotoReading })
            .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("No such account.", ErrorCodes.AuthNoAccount);

        return Ok(Dto(consents.ModelWording, consents.PhotoReading));
    }

    /// <summary>Gives a consent or takes it back. One left out of the request stays as it is.</summary>
    [HttpPut]
    public async Task<ActionResult<ConsentsDto>> Set([FromBody] ConsentsBody request, CancellationToken ct)
    {
        var id = UserId();

        var user = await _db.Users.FirstOrDefaultAsync(row => row.Id == id, ct)
            ?? throw new NotFoundException("No such account.", ErrorCodes.AuthNoAccount);

        var wordingChanged = request.model_wording is bool wording && wording != user.ModelWording;

        if (request.model_wording is bool wanted) user.ModelWording = wanted;
        if (request.photo_reading is bool photo) user.PhotoReading = photo;

        await _db.SaveChangesAsync(ct);

        // The briefs kept for the day were written under the other answer.
        // Taken back, the model's words go, so they are not kept here any
        // longer than they are shown; given, the day's brief is free to be
        // written again and does not wait for the month's total to move.
        if (wordingChanged)
        {
            await _db.DailyBriefs
                .Where(brief => brief.UserId == id
                    && (user.ModelWording || brief.Source == BriefService.ModelSource))
                .ExecuteDeleteAsync(ct);
        }

        return Ok(Dto(user.ModelWording, user.PhotoReading));
    }

    // Whether this server has either service at all goes with the answers, so a
    // client does not offer a switch that would change nothing.
    private ConsentsDto Dto(bool wording, bool reading)
        => new(wording, reading, _model.Enabled, _reader.Enabled);

    private int UserId()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(id, out var userId))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return userId;
    }
}

/// <summary>Both consents as they stand, and whether this server has the services they are about.</summary>
public record ConsentsDto(bool model_wording, bool photo_reading, bool model_available, bool photo_available);

/// <summary>A change to either, or to both. Null leaves that one alone.</summary>
public record ConsentsBody(bool? model_wording, bool? photo_reading);
