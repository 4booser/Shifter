using System.Text.Json;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Shifter.Api.Controllers;

/// <summary>The two files the phones read to let the installed app open an invite link instead of the browser.</summary>
/// <remarks>
/// Only <c>/join</c> is claimed. The shared shift and roster pages are for
/// people who do not have the app, and the password reset has no screen in it,
/// so those links stay with the browser.
///
/// Served by the app rather than as files of the web export: the static files
/// would not serve a name without an extension, and the address fell through
/// to the page for an unknown address. The ids come from configuration
/// (AppLinks), since the Android one is the fingerprint of the key the store
/// build is signed with and only exists once that key does.
/// </remarks>
[AllowAnonymous]
[Route(".well-known")]
public class WellKnownController(IConfiguration configuration) : ControllerBase
{
    /// <summary>The links the app opens: the invite page, with whatever code it carries.</summary>
    private const string JoinPaths = "/join*";

    /// <summary>Read by iOS from both hosts, over https, with no redirect, as JSON.</summary>
    [HttpGet]
    [Route("apple-app-site-association")]
    public ActionResult<AppleAppSiteAssociationDto> AppleAppSiteAssociation()
    {
        string[] apps = Listed("AppLinks:AppleAppIds");

        if (apps.Length == 0) return NotFound();

        return Json(new AppleAppSiteAssociationDto(new AppleAppLinksDto(
        [
            new AppleAppLinkDetailDto(
                apps,
                [
                    new Dictionary<string, string> { ["/"] = JoinPaths, ["comment"] = "An invite into a team" },
                ]),
        ])));
    }

    /// <summary>Read by Android to verify the app's claim on the same links.</summary>
    /// <remarks>
    /// Not found until a fingerprint is set: a file that names no key verifies
    /// nothing, and Android then leaves the links with the browser, which is
    /// what happens without the file anyway.
    /// </remarks>
    [HttpGet]
    [Route("assetlinks.json")]
    public ActionResult<AssetLinkDto[]> AssetLinks()
    {
        string? package = configuration["AppLinks:AndroidPackage"]?.Trim();
        string[] fingerprints = Listed("AppLinks:AndroidFingerprints");

        if (string.IsNullOrEmpty(package) || fingerprints.Length == 0) return NotFound();

        return Json(new[]
        {
            new AssetLinkDto(
                ["delegate_permission/common.handle_all_urls"],
                new AssetLinkTargetDto("android_app", package, fingerprints)),
        });
    }

    /// <summary>A list from configuration, as an array or as one comma-separated value, whichever a host environment found easier to set.</summary>
    private string[] Listed(string key)
    {
        var section = configuration.GetSection(key);
        IEnumerable<string?> values = section.Value is { } single
            ? single.Split(',')
            : section.GetChildren().Select(child => child.Value);

        return values
            .Select(value => value?.Trim())
            .Where(value => !string.IsNullOrEmpty(value))
            .Select(value => value!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>JSON under the bare media type both platforms ask for, with the names exactly as written above.</summary>
    private static ContentResult Json(object value) => new()
    {
        Content = JsonSerializer.Serialize(value),
        ContentType = "application/json",
        StatusCode = StatusCodes.Status200OK,
    };
}

/// <summary>The file iOS reads to let the app open the links it claims.</summary>
public record AppleAppSiteAssociationDto(AppleAppLinksDto applinks);

/// <summary>The links the app claims, per app.</summary>
public record AppleAppLinksDto(AppleAppLinkDetailDto[] details);

/// <summary>The apps that open a set of links, and the paths those links are on.</summary>
public record AppleAppLinkDetailDto(string[] appIDs, Dictionary<string, string>[] components);

/// <summary>One statement Android reads to verify the app's claim on the links.</summary>
public record AssetLinkDto(string[] relation, AssetLinkTargetDto target);

/// <summary>The app a statement is about: its package and the fingerprints of the key it is signed with.</summary>
public record AssetLinkTargetDto(string @namespace, string package_name, string[] sha256_cert_fingerprints);
