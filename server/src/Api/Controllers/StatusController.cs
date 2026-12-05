using System.Diagnostics;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

using Shifter.Api.Extensions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Diagnostics;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Api.Controllers;

/// <summary>What the service can say about itself, out loud.</summary>
[AllowAnonymous]
[Route("shifter/v1/status")]
public class StatusController : ControllerBase
{
    private readonly ShifterDbContext _shifter;
    private readonly TokensDbContext _tokens;
    private readonly ILogger<StatusController> _log;
    private readonly AppClock _clock;
    private readonly ProcessStart _started;

    public StatusController(
        ShifterDbContext shifter,
        TokensDbContext tokens,
        ILogger<StatusController> log,
        AppClock clock,
        ProcessStart started)
    {
        _shifter = shifter;
        _tokens = tokens;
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
        var screen = (request.screen ?? string.Empty).Trim().ToLowerInvariant();

        if (!Screens.Contains(screen)) return NoContent();

        var day = _clock.Today;

        // An upsert rather than a row per open: a table of events is how a
        // counter quietly becomes a log of who did what and when, even when
        // nobody meant it to.
        var rows = await _shifter.ScreenOpens
            .Where(row => row.Day == day && row.Screen == screen)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Count, row => row.Count + 1), ct);

        if (rows == 0)
        {
            _shifter.ScreenOpens.Add(new Shifter.Domain.Entities.ScreenOpen
            {
                Day = day,
                Screen = screen,
                Count = 1,
            });

            try
            {
                await _shifter.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Two opens in the same millisecond raced for the first row of
                // the day. The other one won; the count is one short and
                // nothing about that is worth an error page.
            }
        }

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

        var rows = await _shifter.ScreenOpens
            .AsNoTracking()
            .Where(row => row.Day >= start && row.Day <= end)
            .GroupBy(row => row.Screen)
            .Select(group => new { screen = group.Key, opens = group.Sum(row => row.Count) })
            .OrderByDescending(row => row.opens)
            .ToArrayAsync(ct);

        return Ok(new { from = start, to = end, screens = rows });
    }

    /// <summary>The screens this will count.</summary>
    private static readonly HashSet<string> Screens =
    [
        "calendar", "schedule", "gigs", "payouts", "stats", "report", "assistant",
        "bank", "account", "team", "day", "templates", "year", "cv", "payslip", "roster",
    ];

    public record SeenDto(string? screen);

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var (calendarUp, calendarMs) = await PingAsync(_shifter, ct);
        var (tokensUp, tokensMs) = await PingAsync(_tokens, ct);

        var uptime = _started.Uptime;

        return Ok(new
        {
            ok = calendarUp && tokensUp,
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
                new { name = "accounts-database", ok = tokensUp, latency_ms = (long?)tokensMs },
            },
        });
    }

    /// <summary>A round trip to the database, timed — the only honest liveness answer.</summary>
    private static async Task<(bool Ok, long Ms)> PingAsync(DbContext context, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();

        try
        {
            var ok = await context.Database.CanConnectAsync(ct);

            return (ok, clock.ElapsedMilliseconds);
        }
        catch
        {
            return (false, clock.ElapsedMilliseconds);
        }
    }
}
