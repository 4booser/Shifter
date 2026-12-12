
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Features.Account.Services;
using Shifter.Application.Features.Brief;
using Shifter.Application.Features.Import;
using Shifter.Api.Extensions;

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
    private readonly ConsentsService _consents;
    private readonly GeminiBriefClient _model;
    private readonly PhotoImportService _reader;

    public ConsentsController(ConsentsService consents, GeminiBriefClient model, PhotoImportService reader)
    {
        _consents = consents;
        _model = model;
        _reader = reader;
    }

    [HttpGet]
    public async Task<ActionResult<ConsentsDto>> Get(CancellationToken ct)
        => Ok(Dto(await _consents.GetAsync(User.UserId(), ct)));

    /// <summary>Gives a consent or takes it back. One left out of the request stays as it is.</summary>
    [HttpPut]
    public async Task<ActionResult<ConsentsDto>> Set([FromBody] ConsentsBody request, CancellationToken ct)
        => Ok(Dto(await _consents.SetAsync(User.UserId(), request.model_wording, request.photo_reading, ct)));

    // Whether this server has either service at all goes with the answers, so a
    // client does not offer a switch that would change nothing.
    private ConsentsDto Dto(Consents consents)
        => new(consents.ModelWording, consents.PhotoReading, _model.Enabled, _reader.Enabled);
}

/// <summary>Both consents as they stand, and whether this server has the services they are about.</summary>
public record ConsentsDto(bool model_wording, bool photo_reading, bool model_available, bool photo_available);

/// <summary>A change to either, or to both. Null leaves that one alone.</summary>
public record ConsentsBody(bool? model_wording, bool? photo_reading);
