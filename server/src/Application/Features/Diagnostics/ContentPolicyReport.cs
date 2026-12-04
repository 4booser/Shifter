using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shifter.Application.Features.Diagnostics;

/// <summary>What a browser said the page's content policy refused, cut down to what is safe to keep.</summary>
/// <remarks>
/// Anybody can post one, so nothing in it is trusted: the directive and the
/// keyword are checked against a short alphabet, an address is kept to its
/// origin and the page to its path. A query string is where reset links and
/// invite codes travel, and none of it is written down.
/// </remarks>
public static partial class ContentPolicyReport
{
    /// <summary>A report is a few hundred bytes. Anything far past that is not one.</summary>
    public const int BodyMax = 16 * 1024;

    private const int WordMax = 40;

    private const int OriginMax = 100;

    /// <summary>The parts worth a log line, or null when the body is not a report.</summary>
    public static (string Directive, string Blocked, string Path)? Read(string body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > BodyMax) return null;

        try
        {
            using var document = JsonDocument.Parse(body);

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("csp-report", out var report)
                || report.ValueKind != JsonValueKind.Object) return null;

            string directive = Word(Text(report, "effective-directive") ?? Text(report, "violated-directive"));

            if (directive.Length == 0) return null;

            return (directive, Blocked(Text(report, "blocked-uri")), Page(Text(report, "document-uri")));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement report, string name)
        => report.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>A directive's name, the first word of it: «script-src-elem», never what follows.</summary>
    private static string Word(string? text)
    {
        string word = (text ?? string.Empty).Trim().Split(' ')[0].ToLowerInvariant();

        return Keyword().IsMatch(word) && word.Length <= WordMax ? word : string.Empty;
    }

    /// <summary>A keyword («inline», «eval», «data») as it came, a web address as its origin, anything else as its scheme.</summary>
    /// <remarks>
    /// The scheme is what tells a browser extension («chrome-extension»)
    /// apart from the site's own fault, which is the whole question these
    /// lines are read to answer.
    /// </remarks>
    private static string Blocked(string? text)
    {
        string value = (text ?? string.Empty).Trim();

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is not ("http" or "https")) return Word(uri.Scheme) is { Length: > 0 } scheme ? scheme : "unknown";

            // Rebuilt rather than cut from the address, so nothing before the
            // host rides along; capped, because the host is whatever was posted.
            string origin = $"{uri.Scheme}://{uri.IdnHost}{(uri.IsDefaultPort ? "" : $":{uri.Port}")}";

            return origin.Length > OriginMax ? origin[..OriginMax] : origin;
        }

        string word = Word(value);

        return word.Length > 0 ? word : "unknown";
    }

    /// <summary>The page it happened on, as a path with nothing after it.</summary>
    private static string Page(string? text)
        => Uri.TryCreate((text ?? string.Empty).Trim(), UriKind.Absolute, out var uri)
            ? ClientErrorReport.CleanPath(uri.AbsolutePath)
            : "/";

    [GeneratedRegex("^[a-z][a-z-]*$")]
    private static partial Regex Keyword();
}
