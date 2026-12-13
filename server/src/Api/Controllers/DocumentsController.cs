using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>The papers without which somebody is not allowed on shift.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class DocumentsController : ControllerBase
{
    private readonly DocumentHandler _documents;

    public DocumentsController(DocumentHandler documents) => _documents = documents;

    /// <summary>The papers without which somebody is not allowed on shift.</summary>
    [HttpGet]
    [Route("documents")]
    public async Task<ActionResult<DocumentDto[]>> Documents(CancellationToken ct)
        => Ok(await _documents.ListAsync(User.UserId(), ct));

    [HttpPost]
    [Route("documents")]
    public async Task<ActionResult<DocumentDto>> AddDocument(
        [FromBody] DocumentSaveDto request,
        CancellationToken ct)
        => Ok(await _documents.SaveAsync(User.UserId(), null, request, ct));

    [HttpPut]
    [Route("documents/{id:int}")]
    public async Task<ActionResult<DocumentDto>> UpdateDocument(
        int id,
        [FromBody] DocumentSaveDto request,
        CancellationToken ct)
        => Ok(await _documents.SaveAsync(User.UserId(), id, request, ct));

    [HttpDelete]
    [Route("documents/{id:int}")]
    public async Task<ActionResult> DeleteDocument(
        int id,
        CancellationToken ct)
    {
        await _documents.DeleteAsync(User.UserId(), id, ct);

        return NoContent();
    }
}
