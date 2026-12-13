using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using Shifter.Application.Features.Clients;

namespace Shifter.Api.Controllers;

/// <summary>Which phone builds the server still answers as it should, and which one is the newest.</summary>
/// <remarks>
/// The phone asks on start. Below <c>min_supported</c> it shows nothing but
/// «update the app»: the way out of a build whose fault cannot wait for people
/// to update in their own time, and the date after which a branch kept for an
/// older build can go. Below <c>latest</c> it only mentions the update in its
/// settings. Both come from configuration (ClientPolicy:Ios, ClientPolicy:Android),
/// so either moves with a deploy and without a new build; unset is no gate.
/// </remarks>
[AllowAnonymous]
[Route("shifter/v1/client-policy")]
public class ClientPolicyController(IConfiguration configuration) : ControllerBase
{
    [HttpGet]
    public ActionResult<ClientPolicyDto> Get() => Ok(new ClientPolicyDto(
        Platform("Ios"),
        Platform("Android")));

    private ClientPlatformDto Platform(string name)
    {
        var section = configuration.GetSection($"ClientPolicy:{name}");

        return new ClientPlatformDto(
            ClientVersion.Normalize(section["MinSupported"]),
            ClientVersion.Normalize(section["Latest"]),
            StoreUrl(section["StoreUrl"]));
    }

    /// <summary>A store page, or nothing: the phone opens whatever this says, and only a page over https is a page it should open.</summary>
    private static string? StoreUrl(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri.AbsoluteUri
            : null;
}

/// <summary>The policy for each phone platform.</summary>
public record ClientPolicyDto(ClientPlatformDto ios, ClientPlatformDto android);

/// <summary>One platform's oldest build still answered as it should, its newest build, and where to get it; null where unset.</summary>
public record ClientPlatformDto(string? min_supported, string? latest, string? store_url);
