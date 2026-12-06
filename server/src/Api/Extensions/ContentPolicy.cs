using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.StaticFiles;

namespace Shifter.Api.Extensions;

/// <summary>What a page this server sends is allowed to load and run.</summary>
/// <remarks>
/// The session and its refresh token live in the SPA's localStorage, so a
/// script that gets into a page is the account. Escaping is the first line;
/// this is the second, for the day the first one slips.
/// </remarks>
public static partial class ContentPolicy
{
    public const string Header = "Content-Security-Policy";

    public const string ReportOnlyHeader = "Content-Security-Policy-Report-Only";

    /// <summary>Where the browser sends what the SPA's policy refused, or would have refused.</summary>
    public const string ReportPath = "/shifter/v1/status/csp";

    /// <summary>The setting that turns the SPA's policy from reported into enforced.</summary>
    public const string EnforceSetting = "ContentPolicy:Enforce";

    /// <summary>The pages this server writes for strangers: a roster, a card, a listing, the letters' way out.</summary>
    /// <remarks>
    /// They carry no script at all, so none is allowed — not even a hash.
    /// Inline styles stay: the pages have a style element and colour swatches
    /// in style attributes, and every colour is checked before it is written.
    /// </remarks>
    public const string Scriptless =
        "default-src 'none'; style-src 'unsafe-inline'; img-src 'self'; "
        + "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>Google's sign-in, as its own documentation lists it: the script, its stylesheet, the button's frame and the calls it makes.</summary>
    private const string GoogleScript = "https://accounts.google.com/gsi/client";
    private const string GoogleStyle = "https://accounts.google.com/gsi/style";
    private const string Google = "https://accounts.google.com/gsi/";

    /// <summary>The bank statement is read straight from the browser with the person's own token, which never reaches this server.</summary>
    private const string Monobank = "https://api.monobank.ua";

    /// <summary>The policy for one page of the exported app, given the hashes of the scripts written into it.</summary>
    /// <remarks>
    /// A static export cannot carry a nonce, and every page has its own inline
    /// scripts — the theme stamp and the framework's bootstrap — so each page
    /// is allowed exactly the ones it was built with and nothing else inline.
    /// Styles stay open inline: React and the animations write style
    /// attributes all over the app, and a style cannot read localStorage.
    /// </remarks>
    public static string ForApp(IEnumerable<string> hashes)
    {
        string inline = string.Concat(hashes.Select(hash => $" '{hash}'"));

        return string.Join("; ",
            "default-src 'self'",
            $"script-src 'self'{inline} {GoogleScript}",
            $"style-src 'self' 'unsafe-inline' {GoogleStyle}",
            // Photographs and posters are data: and blob: URLs made in the page.
            "img-src 'self' data: blob:",
            "font-src 'self'",
            $"connect-src 'self' {Google} {Monobank}",
            $"frame-src {Google}",
            "worker-src 'self'",
            "manifest-src 'self'",
            "object-src 'none'",
            "base-uri 'none'",
            "form-action 'self'",
            "frame-ancestors 'none'",
            $"report-uri {ReportPath}");
    }

    /// <summary>The CSP source of every inline script in a page, in order, each once.</summary>
    /// <remarks>
    /// A hash covers the script's text exactly as the browser reads it, which
    /// is the file's bytes with line breaks normalised; an empty script never
    /// runs and is never checked, so it needs none.
    /// </remarks>
    public static IReadOnlyList<string> InlineScriptHashes(string html)
    {
        var hashes = new List<string>();

        foreach (Match match in Scripts().Matches(html))
        {
            if (Source().IsMatch(match.Groups["attributes"].Value)) continue;

            string text = match.Groups["text"].Value.Replace("\r\n", "\n").Replace('\r', '\n');

            if (text.Length == 0) continue;

            string hash = "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

            if (!hashes.Contains(hash)) hashes.Add(hash);
        }

        return hashes;
    }

    /// <summary>The export's page for an address it has no page for, sent by the fallback and by its own name.</summary>
    public const string NotFoundPage = "404.html";

    /// <summary>Every page of the exported app gets its own policy, read from the file as it is served.</summary>
    /// <remarks>
    /// Computed from the very bytes going out, so the hashes cannot drift from
    /// the build: whatever was exported is what is allowed. Each file is read
    /// once per version of it and then remembered.
    ///
    /// Sent as Report-Only until <see cref="EnforceSetting"/> says otherwise. A
    /// meta tag cannot report without enforcing, and a release that went out
    /// enforcing a wrong policy would be a blank site.
    /// </remarks>
    public static Action<StaticFileResponseContext> ForAppPages(bool enforce)
    {
        var known = new ConcurrentDictionary<string, (DateTimeOffset Changed, string Policy)>();
        string header = enforce ? Header : ReportOnlyHeader;

        return context =>
        {
            var file = context.File;

            if (!file.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) return;

            string key = file.PhysicalPath ?? file.Name;

            if (!known.TryGetValue(key, out var entry) || entry.Changed != file.LastModified)
            {
                using var reader = new StreamReader(file.CreateReadStream(), Encoding.UTF8);

                entry = (file.LastModified, ForApp(InlineScriptHashes(reader.ReadToEnd())));
                known[key] = entry;
            }

            context.Context.Response.Headers[header] = entry.Policy;

            // The page that says there is no such page says it in the status
            // too, so a search engine drops the address instead of keeping it
            // as a page of the site. Only over a plain 200: an answer that a
            // cached copy is still good keeps its own status.
            if (file.Name.Equals(NotFoundPage, StringComparison.OrdinalIgnoreCase)
                && context.Context.Response.StatusCode == StatusCodes.Status200OK)
            {
                context.Context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        };
    }

    [GeneratedRegex(@"<script\b(?<attributes>[^>]*)>(?<text>.*?)</script\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Scripts();

    [GeneratedRegex(@"(^|\s)src\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex Source();
}

/// <summary>Marks a controller whose pages carry no script, and sends <see cref="ContentPolicy.Scriptless"/> with every answer.</summary>
/// <remarks>Enforced, not reported: there is nothing on these pages a strict policy could break.</remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ScriptlessPagesAttribute : ResultFilterAttribute
{
    public override void OnResultExecuting(ResultExecutingContext context)
    {
        context.HttpContext.Response.Headers[ContentPolicy.Header] = ContentPolicy.Scriptless;

        base.OnResultExecuting(context);
    }
}
