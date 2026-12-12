using System.Collections.Concurrent;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Demo;

namespace Shifter.Api.Controllers;

/// <summary>«Посмотреть на примере» for the whole application.</summary>
[AllowAnonymous]
[Route("shifter/v1/demo")]
public sealed class DemoController : ControllerBase
{
    private readonly DemoService _demo;

    public DemoController(DemoService demo) => _demo = demo;

    /* Five a quarter of an hour from one address. */
    // Five rather than three: the suite that proves this works asks for
    // three of them in a row from one address, and a limit a test trips over
    // is a limit somebody will quietly raise at the wrong moment.
    private const int PerWindow = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private static readonly ConcurrentDictionary<string, List<DateTimeOffset>> Recent = new();

    [HttpPost]
    public async Task<ActionResult<AuthResponseDto>> Start(CancellationToken ct)
    {
        Allow(HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");

        return Ok(await _demo.StartAsync(ct));
    }

    private static void Allow(string address)
    {
        var now = DateTimeOffset.UtcNow;

        var seen = Recent.AddOrUpdate(
            address,
            _ => [now],
            (_, list) =>
            {
                lock (list)
                {
                    list.RemoveAll(at => now - at > Window);
                    list.Add(now);

                    return list;
                }
            });

        int count;

        lock (seen) count = seen.Count;

        if (count > PerWindow)
        {
            throw new TooManyAttemptsException(
                "Too many demonstration accounts from here. Try again in a quarter of an hour.",
                Window);
        }
    }
}
