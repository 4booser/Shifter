using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Webhooks.DTOs;
using Shifter.Application.Features.Webhooks.Services.Interfaces;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>The manager: the owner's side of the webhooks.</summary>
[Authorize]
[Route("shifter/v1/webhooks")]
public class WebhooksController : ControllerBase
{
    /// <summary>A pasted example payload, not a delivery: far smaller.</summary>
    private const int MaxTestBytes = 64 * 1024;

    private readonly IWebhookHandler _webhooks;

    public WebhooksController(IWebhookHandler webhooks) => _webhooks = webhooks;

    [HttpGet]
    public async Task<ActionResult<WebhookDto[]>> List(CancellationToken ct)
        => Ok(await _webhooks.ListAsync(User.UserId(), ct));

    [HttpPost]
    public async Task<ActionResult<WebhookDto>> Create(
        [FromBody] WebhookSaveDto request,
        CancellationToken ct)
        => Ok(await _webhooks.CreateAsync(request, User.UserId(), ct));

    [HttpPut]
    [Route("{id:int}")]
    public async Task<ActionResult<WebhookDto>> Update(
        int id,
        [FromBody] WebhookSaveDto request,
        CancellationToken ct)
        => Ok(await _webhooks.UpdateAsync(request, User.UserId(), id, ct));

    /// <summary>New address and new key together, for when either has been somewhere it should not have been.</summary>
    [HttpPost]
    [Route("{id:int}/token")]
    public async Task<ActionResult<WebhookDto>> Rotate(int id, CancellationToken ct)
        => Ok(await _webhooks.RotateAsync(User.UserId(), id, ct));

    [HttpDelete]
    [Route("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await _webhooks.DeleteAsync(User.UserId(), id, ct);

        return NoContent();
    }

    /// <summary>What arrived lately, with the bodies as they were sent.</summary>
    [HttpGet]
    [Route("{id:int}/deliveries")]
    public async Task<ActionResult<DeliveryDto[]>> Deliveries(int id, CancellationToken ct)
        => Ok(await _webhooks.DeliveriesAsync(User.UserId(), id, ct));

    /// <summary>Runs a stored body through the endpoint again, which is what makes a corrected mapping worth anything: the…</summary>
    [HttpPost]
    [Route("deliveries/{deliveryId:int}/replay")]
    public async Task<ActionResult<IngestResultDto>> Replay(
        int deliveryId,
        CancellationToken ct)
        => Ok(await _webhooks.ReplayAsync(User.UserId(), deliveryId, ct));

    /// <summary>Reads a pasted payload and reports what it would write.</summary>
    [HttpPost]
    [Route("{id:int}/test")]
    public async Task<ActionResult<IngestResultDto>> Test(
        int id,
        [FromQuery] bool apply,
        CancellationToken ct)
        => Ok(await _webhooks.TestAsync(User.UserId(), id, await ReadBodyAsync(ct), apply, ct));

    private async Task<string> ReadBodyAsync(CancellationToken ct)
    {
        byte[] buffer = new byte[MaxTestBytes + 1];
        int filled = 0;

        while (filled < buffer.Length)
        {
            int read = await Request.Body.ReadAsync(buffer.AsMemory(filled), ct);

            if (read == 0) break;

            filled += read;
        }

        if (filled > MaxTestBytes)
            throw new ValidationException("That payload is too large to try here.", ErrorCodes.RequestTooLarge);

        return Encoding.UTF8.GetString(buffer, 0, filled);
    }
}
