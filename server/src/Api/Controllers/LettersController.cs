using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Api.Extensions;
using Shifter.Api.Pages;
using Shifter.Application.Features.Mail;

namespace Shifter.Api.Controllers;

/// <summary>The way out of the month's letter.</summary>
[AllowAnonymous]
[ScriptlessPages]
[Route("letters")]
public class LettersController : ControllerBase
{
    private readonly LetterSubscriptions _letters;

    public LettersController(LetterSubscriptions letters) => _letters = letters;

    [HttpGet("stop")]
    [HttpPost("stop")]
    public async Task<IActionResult> Stop([FromQuery] string? key, CancellationToken ct)
    {
        // The same page either way. A link that says "no such subscription"
        // turns the unsubscribe endpoint into a way of testing whether a key
        // is real, and it worries the person who clicked twice.
        await _letters.StopAsync(key, ct);

        return Content(Page, "text/html; charset=utf-8");
    }

    /// <summary>
    /// In the shell every page a stranger opens is written into, so it is the
    /// apps' palette, light or dark as the reader's system is, and not a copy
    /// of its own. In Russian, the language the letter itself is written in.
    /// </summary>
    private static readonly string Page = PublicPage.Render(
        uk: false,
        title: "Письма отключены · Shifter",
        head: "",
        body: """
            <h1>Письма отключены</h1>
            <p class="lede">Больше не пришлём. Включить обратно можно в настройках аккаунта.</p>
            """,
        footer: "Открыть");
}
