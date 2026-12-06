using System.Text.RegularExpressions;

namespace Shifter.Application.Features.Clients;

/// <summary>Which build of the app a request came from, as the app says itself.</summary>
/// <remarks>
/// The phone names itself in <see cref="Header"/>: <c>mobile/1.2.0+14 (ios)</c>.
/// Until it did, the server could only guess a build from the shape of a body,
/// and no branch kept for an older build could ever be removed: nothing said
/// whether that build was still out there. The request log now says.
/// </remarks>
public static partial class ClientVersion
{
    /// <summary>The header every request from the phone carries.</summary>
    public const string Header = "X-Shifter-Client";

    /// <summary>What the log says for a request that did not name itself: the site, a script, or a phone build from before the header.</summary>
    public const string Unnamed = "none";

    private const int TagMax = 60;

    /// <summary>The header as the log may keep it: printable, short, and «none» when there is nothing to keep.</summary>
    public static string Tag(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return Unnamed;

        string text = NotTaggish().Replace(header.Trim(), string.Empty);

        if (text.Length == 0) return Unnamed;

        return text.Length > TagMax ? text[..TagMax] : text;
    }

    /// <summary>A version as the stores number them, «1.4.2», or null for anything else.</summary>
    /// <remarks>
    /// Checked where the setting is read rather than trusted: a minimum the
    /// phone cannot compare against would either lock everybody out or nobody,
    /// and which of the two would depend on the phone's parser.
    /// </remarks>
    public static string? Normalize(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;

        string text = version.Trim();

        return StoreVersion().IsMatch(text) ? text : null;
    }

    [GeneratedRegex(@"[^A-Za-z0-9 ._+/()-]")]
    private static partial Regex NotTaggish();

    [GeneratedRegex(@"^\d{1,4}(\.\d{1,4}){0,2}$")]
    private static partial Regex StoreVersion();
}
