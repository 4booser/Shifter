using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using Shifter.Api.Extensions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Diagnostics;

namespace Shifter.Api.Controllers;

/// <summary>What the service can say about itself, out loud.</summary>
[AllowAnonymous]
[Route("shifter/v1/status")]
public class StatusController : ControllerBase
{
    private readonly StatusService _status;
    private readonly ILogger<StatusController> _log;
    private readonly AppClock _clock;
    private readonly ProcessStart _started;

    public StatusController(
        StatusService status,
        ILogger<StatusController> log,
        AppClock clock,
        ProcessStart started)
    {
        _status = status;
        _log = log;
        _clock = clock;
        _started = started;
    }

    /// <summary>A crash the browser saw.</summary>
    [HttpPost]
    [Route("client-error")]
    [EnableRateLimiting(HardeningExtensions.ClientErrorPolicy)]
    public IActionResult ClientError([FromBody] ClientErrorDto request)
    {
        string message = ClientErrorReport.Clean(request.message);

        // An empty report is a client bug of its own, not something to log.
        if (message.Length == 0) return NoContent();

        _log.LogWarning(
            "Client error on {Path} (build {Build}): {Message}",
            ClientErrorReport.CleanPath(request.path),
            ClientErrorReport.CleanBuild(request.build),
            message);

        return NoContent();
    }

    /// <summary>What a broken page is allowed to tell us about itself.</summary>
    public record ClientErrorDto(string? message, string? path, string? build);

    /// <summary>Something the app's content policy refused, or would have refused while it only reports.</summary>
    /// <remarks>
    /// Read by hand rather than bound: browsers send it as
    /// application/csp-report, which no formatter here takes. Always 204:
    /// a browser does nothing with the answer, and a report that is not one
    /// is simply not written down.
    /// </remarks>
    [HttpPost]
    [Route("csp")]
    [EnableRateLimiting(HardeningExtensions.ContentPolicyPolicy)]
    public async Task<IActionResult> ContentPolicyBreach(CancellationToken ct)
    {
        var buffer = new char[ContentPolicyReport.BodyMax + 1];
        using var reader = new StreamReader(Request.Body);
        int read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);

        var report = ContentPolicyReport.Read(new string(buffer, 0, read));

        if (report is { } seen)
        {
            _log.LogWarning(
                "Content policy on {Path}: {Directive} refused {Blocked}",
                seen.Path,
                seen.Directive,
                seen.Blocked);
        }

        return NoContent();
    }

    /// <summary>One screen was opened.</summary>
    [HttpPost]
    [Route("seen")]
    [EnableRateLimiting(HardeningExtensions.SeenPolicy)]
    public async Task<IActionResult> Seen([FromBody] SeenDto request, CancellationToken ct)
    {
        await _status.CountOpenAsync(request.screen, ct);

        return NoContent();
    }

    /// <summary>The counters, for whoever wants to see what this application knows about its own use — which is exactly this…</summary>
    [HttpGet]
    [Route("seen")]
    public async Task<ActionResult<object>> SeenSoFar(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        CancellationToken ct)
    {
        var today = _clock.Today;
        var start = from ?? today.AddDays(-29);
        var end = to ?? today;

        var rows = await _status.OpensAsync(start, end, ct);

        return Ok(new { from = start, to = end, screens = rows });
    }

    public record SeenDto(string? screen);

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var (calendarUp, calendarMs) = await _status.PingAsync(ct);

        var uptime = _started.Uptime;

        return Ok(new
        {
            ok = calendarUp,
            checked_at = DateTime.UtcNow.ToString("O"),
            uptime_seconds = (long)uptime.TotalSeconds,
            version = typeof(StatusController).Assembly.GetName().Version?.ToString() ?? "dev",
            // The commit this container was built from. One curl after a
            // deploy answers «а тот ли код отвечает» — the assembly version
            // above has said 1.0.0.0 through every build there has been.
            build = Environment.GetEnvironmentVariable("BUILD_REF") ?? "dev",
            services = new object[]
            {
                // No figure for the app itself: this response is the
                // measurement, and «0 мс» beside «17 мс» read as a reading
                // nobody took rather than a round trip nobody made.
                new { name = "api", ok = true, latency_ms = (long?)null },
                new { name = "calendar-database", ok = calendarUp, latency_ms = (long?)calendarMs },
            },
        });
    }
}
