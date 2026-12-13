using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Application.Features.Push;
using Shifter.Api.Extensions;

namespace Shifter.Api.Controllers;

/// <summary>Web push subscriptions: the browser hands over its endpoint and keys, the scheduler does the rest.</summary>
[Authorize]
[Route("shifter/v1/push")]
public class PushController : ControllerBase
{
    private readonly PushDevices _devices;
    private readonly BrowserSubscriptions _browsers;

    public PushController(PushDevices devices, BrowserSubscriptions browsers)
    {
        _devices = devices;
        _browsers = browsers;
    }

    // A phone registering its push address.
    [HttpPost("device")]
    public async Task<ActionResult<DeviceSettingsDto>> Device(
        [FromBody] DeviceTokenDto request,
        CancellationToken ct)
        => Ok(await _devices.RegisterAsync(User.UserId(), request, ct));

    /// <summary>The token travels in the body, as the browser's address does below: a path is written to every request log on the way.</summary>
    [HttpDelete("device")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ForgetDevice([FromBody] ForgetDeviceDto request, CancellationToken ct)
    {
        await _devices.ForgetAsync(User.UserId(), request.token, ct);

        return NoContent();
    }

    /// <summary>The applicationServerKey the browser subscribes against.</summary>
    [HttpGet("public-key")]
    public ActionResult<PushKeyDto> PublicKey()
        => _browsers.Enabled ? Ok(new PushKeyDto(_browsers.PublicKey)) : NotFound();

    /// <summary>Upserts by endpoint: re-subscribing updates, never duplicates.</summary>
    [HttpPut("subscription")]
    public async Task<ActionResult> Subscribe([FromBody] PushSubscribeDto request, CancellationToken ct)
    {
        if (!_browsers.Enabled) return NotFound();

        await _browsers.SubscribeAsync(User.UserId(), request, ct);

        return NoContent();
    }

    /// <summary>
    /// Whether this browser is still on the list. The server drops an address
    /// the push service no longer knows, or one that fails the rule, and the
    /// browser goes on believing it is subscribed: the app asks here when it
    /// starts and subscribes again when the answer is no.
    /// </summary>
    [HttpPost("subscription/check")]
    public async Task<ActionResult<PushCheckAnswer>> Check([FromBody] PushCheckDto request, CancellationToken ct)
    {
        if (!_browsers.Enabled) return NotFound();

        return Ok(new PushCheckAnswer(await _browsers.IsKeptAsync(User.UserId(), request, ct)));
    }

    [HttpDelete("subscription")]
    public async Task<ActionResult> Unsubscribe([FromBody] PushUnsubscribeDto request, CancellationToken ct)
    {
        await _browsers.UnsubscribeAsync(User.UserId(), request.Endpoint, ct);

        return NoContent();
    }

    /// <summary>Fires a real notification at the caller's devices right now.</summary>
    [HttpPost("test")]
    public async Task<ActionResult> Test(CancellationToken ct)
    {
        if (!_browsers.Enabled) return NotFound();

        return await _browsers.TestAsync(User.UserId(), ct) ? NoContent() : NotFound();
    }
}

/// <summary>The applicationServerKey a browser subscribes against.</summary>
public record PushKeyDto(string key);
